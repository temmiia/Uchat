using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UChat.Application.Messages;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Route("api/conversations/{conversationId:guid}/messages")]
[Authorize]
public sealed class MessagesController : ControllerBase
{
    private readonly AppDbContext _dbContext;
    private readonly MessageService _messageService;
    private readonly ChatEventPublisher _eventPublisher;
    private readonly UserBlockService _blockService;
    private readonly MessageStatusService _statusService;
    private readonly ILogger<MessagesController> _logger;

    public MessagesController(
        AppDbContext dbContext,
        MessageService messageService,
        ChatEventPublisher eventPublisher,
        ILogger<MessagesController> logger,
        UserBlockService? blockService = null,
        MessageStatusService? statusService = null)
    {
        _dbContext = dbContext;
        _messageService = messageService;
        _eventPublisher = eventPublisher;
        _logger = logger;
        _blockService = blockService ?? new UserBlockService(dbContext);
        _statusService = statusService ?? new MessageStatusService(dbContext, eventPublisher);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MessageResponse>>> GetMessages(
        [FromRoute] Guid conversationId,
        [FromQuery] int limit = 50,
        [FromQuery] DateTime? before = null,
        [FromQuery] DateTime? after = null,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();

        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var isMember = await CheckMembershipAsync(
            conversationId, accountId, cancellationToken);

        if (!isMember)
        {
            _logger.LogWarning("Security event: Forbidden history access attempt by account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            return Forbid();
        }

        var messages = await _messageService.GetMessagesAsync(
            conversationId,
            limit,
            before,
            after,
            cancellationToken);

        var foreignIds = messages
            .Where(m => m.SenderAccountId != accountId)
            .Select(m => m.MessageId)
            .ToArray();

        if (foreignIds.Length > 0)
        {
            await _statusService.MarkMessagesDeliveredAsync(
                conversationId,
                accountId,
                foreignIds,
                ct: cancellationToken);
        }

        return Ok(messages);
    }

    [HttpGet("grouped")]
    public async Task<ActionResult<
    IReadOnlyList<MessageDateGroupResponse>>> GetGroupedMessages(
        [FromRoute] Guid conversationId,
        [FromQuery] string? timeZoneId = null,
        [FromQuery] int limit = 50,
        [FromQuery] DateTime? before = null,
        [FromQuery] DateTime? after = null,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();

        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var isMember = await CheckMembershipAsync(
            conversationId,
            accountId,
            cancellationToken);

        if (!isMember)
        {
            return Forbid();
        }

        try
        {
            var groups = await _messageService.GetGroupedMessagesAsync(
                conversationId,
                timeZoneId,
                limit,
                before,
                after,
                cancellationToken);

            return Ok(groups);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                error = ex.Message
            });
        }
    }

    [HttpPost]
    public async Task<ActionResult<MessageResponse>> SendMessage(
        [FromRoute] Guid conversationId,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!IsPlaintextAllowed())
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = "E2EE_REQUIRED",
                    error = PlaintextMessagePolicy.Error
                });
        }

        var accountId = GetCurrentAccountId();

        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var isMember = await CheckMembershipAsync(
            conversationId, accountId, cancellationToken);

        if (!isMember)
        {
            _logger.LogWarning("Security event: Forbidden history access attempt by account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            return Forbid();
        }

        if (await IsDirectConversationBlockedAsync(conversationId, accountId, cancellationToken))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = UserBlockService.BlockedErrorCode,
                    error = UserBlockService.BlockedErrorMessage
                });
        }

        try
        {
            var (response, isDuplicate) =
                await _messageService.SaveMessageAsync(
                    conversationId,
                    accountId,
                    request.Content,
                    request.ClientMessageId,
                    request.CreatedAtUtc,
                    cancellationToken,
                    request.ReplyToMessageId);

            if (!isDuplicate)
            {
                var messageEntity = await _dbContext.Messages
    .AsNoTracking()
    .Include(m => m.Sender)
    .Include(m => m.ReplyToMessage)
        .ThenInclude(r => r!.Sender)
    .FirstOrDefaultAsync(
        m => m.MessageId == response.MessageId,
        cancellationToken);

                if (messageEntity is not null)
                {
                    var memberIds = await _dbContext.Members
                        .AsNoTracking()
                        .Where(m => m.ConversationId == conversationId)
                        .Select(m => m.AccountId)
                        .ToListAsync(cancellationToken);

                    await _eventPublisher.PublishMessageCreatedAsync(
                        messageEntity,
                        memberIds,
                        cancellationToken);

                    await PublishUnreadUpdatesForRecipientsAsync(
                        conversationId,
                        accountId,
                        cancellationToken);
                }

                _logger.LogInformation("Message {MessageId} created in conversation {ConversationId} by account {AccountId}", response.MessageId, conversationId, accountId);

                return StatusCode(
                    StatusCodes.Status201Created, response);
            }

            return Ok(response);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("{messageId:guid}")]
    [HttpPatch("{messageId:guid}")]
    public async Task<IActionResult> EditMessage(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        [FromBody] EditMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!IsPlaintextAllowed())
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = "E2EE_REQUIRED",
                    error = PlaintextMessagePolicy.Error
                });
        }

        var accountId = GetCurrentAccountId();

        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var isMember = await CheckMembershipAsync(conversationId, accountId, cancellationToken);
        if (!isMember)
        {
            _logger.LogWarning("Security event: Forbidden history access attempt by account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            return Forbid();
        }

        try
        {
            var response = await _messageService.EditMessageAsync(
                conversationId,
                messageId,
                accountId,
                request.Content,
                cancellationToken);

            var messageEntity = await _dbContext.Messages
                .AsNoTracking()
                .Include(m => m.Sender)
                .Include(m => m.ReplyToMessage)
                    .ThenInclude(r => r!.Sender)
                .FirstOrDefaultAsync(m => m.MessageId == response.MessageId, cancellationToken);

            if (messageEntity is not null)
            {
                await _eventPublisher.PublishMessageEditedAsync(messageEntity, cancellationToken);
            }

            _logger.LogInformation("Message {MessageId} edited in conversation {ConversationId} by account {AccountId}", messageId, conversationId, accountId);

            return Ok(response);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogWarning("Security event: Unauthorized message modification attempt by account {AccountId} for message {MessageId}", accountId, messageId);
            return Forbid();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("{messageId:guid}")]
    public async Task<IActionResult> DeleteMessage(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        CancellationToken cancellationToken = default)
    {
        if (!IsPlaintextAllowed())
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = "E2EE_REQUIRED",
                    error = PlaintextMessagePolicy.Error
                });
        }

        var accountId = GetCurrentAccountId();

        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var isMember = await CheckMembershipAsync(conversationId, accountId, cancellationToken);
        if (!isMember)
        {
            _logger.LogWarning("Security event: Forbidden history access attempt by account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            return Forbid();
        }

        try
        {
            await _messageService.DeleteMessageAsync(
                conversationId,
                messageId,
                accountId,
                cancellationToken);

            await _statusService.RemovePinOnMessageDeleteAsync(
                conversationId,
                messageId,
                cancellationToken);

            await _eventPublisher.PublishMessageDeletedAsync(conversationId, messageId, cancellationToken);

            _logger.LogInformation("Message {MessageId} deleted in conversation {ConversationId} by account {AccountId}", messageId, conversationId, accountId);

            return NoContent();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogWarning("Security event: Unauthorized message modification attempt by account {AccountId} for message {MessageId}", accountId, messageId);
            return Forbid();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("statuses")]
    public async Task<ActionResult<IReadOnlyList<MessageStatusSummaryResponse>>> GetStatuses(
        [FromRoute] Guid conversationId,
        [FromQuery] Guid[]? messageIds = null,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            var statuses = await _statusService.GetMessageStatusesAsync(
                conversationId,
                accountId,
                messageIds,
                cancellationToken);

            return Ok(statuses);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{messageId:guid}/delivered")]
    public async Task<IActionResult> MarkMessageDelivered(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            var result = await _statusService.MarkMessagesDeliveredAsync(
                conversationId,
                accountId,
                new[] { messageId },
                ct: cancellationToken);

            return Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{messageId:guid}/read")]
    public async Task<IActionResult> MarkMessageRead(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            var result = await _statusService.MarkConversationAsReadAsync(
                conversationId,
                accountId,
                upToMessageId: messageId,
                ct: cancellationToken);

            return Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpPost("{messageId:guid}/pin")]
    public async Task<IActionResult> PinMessage(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            var pin = await _statusService.PinMessageAsync(
                conversationId,
                messageId,
                accountId,
                cancellationToken);

            return Ok(pin);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpDelete("{messageId:guid}/pin")]
    public async Task<IActionResult> UnpinMessage(
        [FromRoute] Guid conversationId,
        [FromRoute] Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            await _statusService.UnpinMessageAsync(
                conversationId,
                messageId,
                accountId,
                cancellationToken);

            return NoContent();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    private async Task<bool> IsDirectConversationBlockedAsync(
        Guid conversationId,
        string senderAccountId,
        CancellationToken cancellationToken)
    {
        var conv = await _dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
            .FirstOrDefaultAsync(c => c.ConversationId == conversationId, cancellationToken);

        if (conv is null || conv.Type != ConversationType.Direct)
        {
            return false;
        }

        var otherAccountId = conv.Members
            .FirstOrDefault(m => m.AccountId != senderAccountId)?.AccountId;

        return !string.IsNullOrWhiteSpace(otherAccountId) &&
               await _blockService.IsBlockedBetweenAsync(senderAccountId, otherAccountId, cancellationToken);
    }

    private async Task PublishUnreadUpdatesForRecipientsAsync(
        Guid conversationId,
        string senderAccountId,
        CancellationToken cancellationToken)
    {
        var recipientMembers = await _dbContext.Members
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.AccountId != senderAccountId)
            .ToListAsync(cancellationToken);

        foreach (var member in recipientMembers)
        {
            var count = await _statusService.GetUnreadCountAsync(
                conversationId,
                member.AccountId,
                member.LastReadAtUtc,
                cancellationToken);

            await _eventPublisher.PublishUnreadCountChangedAsync(
                conversationId,
                count,
                member.AccountId,
                cancellationToken);
        }
    }

    private bool IsPlaintextAllowed()
    {
        var services = HttpContext.RequestServices;

        return PlaintextMessagePolicy.IsAllowed(
            services.GetRequiredService<IConfiguration>(),
            services.GetRequiredService<IWebHostEnvironment>());
    }

    private string? GetCurrentAccountId() =>
        User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    private Task<bool> CheckMembershipAsync(
        Guid conversationId,
        string accountId,
        CancellationToken cancellationToken) =>
        _dbContext.Members
            .AsNoTracking()
            .AnyAsync(
                m => m.ConversationId == conversationId &&
                     m.AccountId == accountId,
                cancellationToken);
}

