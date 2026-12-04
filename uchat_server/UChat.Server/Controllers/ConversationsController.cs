using UChat.Server.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;

namespace UChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/conversations")]
public sealed class ConversationsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ChatEventPublisher _events;
    private readonly UserPresenceTracker? _presenceTracker;
    private readonly UserBlockService _blockService;
    private readonly MessageStatusService _statusService;

    public ConversationsController(
        AppDbContext db,
        ChatEventPublisher events,
        UserPresenceTracker? presenceTracker = null,
        UserBlockService? blockService = null,
        MessageStatusService? statusService = null)
    {
        _db = db;
        _events = events;
        _presenceTracker = presenceTracker;
        _blockService = blockService ?? new UserBlockService(db);
        _statusService = statusService ?? new MessageStatusService(db, events);
    }

    private string? CurrentAccountId =>
        User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    public sealed record CreateDirectRequest(
        string TargetUsername);

    public sealed record CreateGroupRequest(
        string Title,
        string[] MemberUsernames);

    public sealed record MarkReadRequest(
        Guid? MessageId = null,
        DateTime? UpToUtc = null);

    public sealed record MarkDeliveredRequest(
        Guid[]? MessageIds = null,
        DateTime? UpToUtc = null);

    public sealed record ConversationResponse(
        Guid ConversationId,
        string Type,
        string DisplayName,
        string? TargetUsername,
        string? MyRole = null,
        string? AvatarUrl = null,
        string? TargetAvatarUrl = null,
        int UnreadCount = 0,
        DateTime? LastReadAtUtc = null,
        Guid? LastReadMessageId = null,
        bool IsTargetOnline = false,
        DateTime? TargetLastSeenAtUtc = null,
        bool IsBlockedByMe = false,
        bool HasBlockedMe = false,
        int PinnedMessageCount = 0,
        PinnedMessageResponse? LatestPinnedMessage = null);

    [HttpGet]
    public async Task<IActionResult> GetMyConversations(
        CancellationToken cancellationToken)
    {
        var accountId = CurrentAccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var conversations = await _db.Conversations
            .AsNoTracking()
            .Where(c => c.Members.Any(
                m => m.AccountId == accountId))
            .Include(c => c.Members)
                .ThenInclude(m => m.User)
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var result = new List<ConversationResponse>(conversations.Count);
        foreach (var conversation in conversations)
        {
            result.Add(await BuildResponseAsync(conversation, accountId, cancellationToken));
        }

        return Ok(result);
    }

    [HttpGet("unread")]
    public async Task<IActionResult> GetUnreadSummary(
        CancellationToken cancellationToken)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var summary = await _statusService.GetUnreadSummaryAsync(accountId, cancellationToken);
        return Ok(summary);
    }

    [HttpPost("direct")]
    public async Task<IActionResult> CreateDirect(
        [FromBody] CreateDirectRequest request,
        CancellationToken cancellationToken)
    {
        var accountId = CurrentAccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var username = request?.TargetUsername?
            .Trim()
            .TrimStart('@')
            .Trim();

        if (string.IsNullOrWhiteSpace(username))
            return BadRequest(new
            {
                error = "Username is required."
            });

        var target = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(
                u => u.UserName.ToUpper() == username.ToUpper(),
                cancellationToken);

        if (target is null)
            return NotFound(new
            {
                error = "User not found."
            });

        if (target.AccountId == accountId)
            return BadRequest(new
            {
                error = "Cannot chat with yourself."
            });

        if (await _blockService.IsBlockedBetweenAsync(accountId, target.AccountId, cancellationToken))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = UserBlockService.BlockedErrorCode,
                    error = UserBlockService.BlockedErrorMessage
                });
        }

        await using var transaction =
            await _db.Database.BeginTransactionAsync(
                cancellationToken);

        var existing = await _db.Conversations
            .AsNoTracking()
            .Where(c => c.Type == ConversationType.Direct)
            .Where(c => c.Members.Any(
                m => m.AccountId == accountId))
            .Where(c => c.Members.Any(
                m => m.AccountId == target.AccountId))
            .Where(c => c.Members.Count() == 2)
            .Select(c => c.ConversationId)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing != Guid.Empty)
        {
            return Ok(new ConversationResponse(
                existing,
                "Direct",
                target.DisplayName,
                target.UserName,
                MemberRole.Member.ToString(),
                target.AvatarUrl,
                target.AvatarUrl));
        }

        var conversation =
            new Conversation(ConversationType.Direct);

        _db.Conversations.Add(conversation);

        _db.Members.Add(
            new ConversationMember(
                conversation.ConversationId,
                accountId));

        _db.Members.Add(
            new ConversationMember(
                conversation.ConversationId,
                target.AccountId));

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await _events.PublishConversationCreatedAsync(
            conversation.ConversationId,
            new[] { accountId, target.AccountId });

        return StatusCode(
            StatusCodes.Status201Created,
            new ConversationResponse(
                conversation.ConversationId,
                "Direct",
                target.DisplayName,
                target.UserName,
                MemberRole.Member.ToString(),
                target.AvatarUrl,
                target.AvatarUrl));
    }

    [HttpPost("group")]
    public async Task<IActionResult> CreateGroup(
        [FromBody] CreateGroupRequest request,
        CancellationToken cancellationToken)
    {
        var accountId = CurrentAccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var title = request.Title?.Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            return BadRequest(new
            {
                error = "Group title is required."
            });
        }

        if (title.Length > 128)
        {
            return BadRequest(new
            {
                error = "Group title cannot exceed 128 characters."
            });
        }

        var owner = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(
                u => u.AccountId == accountId,
                cancellationToken);

        if (owner is null)
            return Unauthorized();

        var usernames = (request.MemberUsernames
                ?? Array.Empty<string>())
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(u => !string.Equals(
                u,
                owner.UserName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (usernames.Length == 0)
        {
            return BadRequest(new
            {
                error = "Add at least one group member."
            });
        }

        if (usernames.Length > 99)
        {
            return BadRequest(new
            {
                error = "A group cannot exceed 100 members."
            });
        }

        var normalizedUsernames = usernames
            .Select(u => u.ToUpperInvariant())
            .ToArray();

        var users = await _db.Users
            .AsNoTracking()
            .Where(u => normalizedUsernames.Contains(
                u.UserName.ToUpper()))
            .ToListAsync(cancellationToken);

        var foundUsernames = users
            .Select(u => u.UserName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missingUsernames = usernames
            .Where(u => !foundUsernames.Contains(u))
            .ToArray();

        if (missingUsernames.Length > 0)
        {
            return NotFound(new
            {
                error = "Some users were not found.",
                usernames = missingUsernames
            });
        }

        var memberIds = users
            .Select(u => u.AccountId)
            .Where(id => id != accountId)
            .Distinct()
            .ToList();

        if (memberIds.Count == 0)
        {
            return BadRequest(new
            {
                error = "Add at least one group member."
            });
        }

        var conversation = new Conversation(
            ConversationType.Group,
            title);

        await using var transaction =
            await _db.Database.BeginTransactionAsync(
                cancellationToken);

        _db.Conversations.Add(conversation);

        // The authenticated creator becomes the owner.
        _db.Members.Add(
            new ConversationMember(
                conversation.ConversationId,
                accountId,
                MemberRole.Owner));

        // Invited users become regular members.
        foreach (var memberId in memberIds)
        {
            _db.Members.Add(
                new ConversationMember(
                    conversation.ConversationId,
                    memberId,
                    MemberRole.Member));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Notify every participant after saving the group.
        memberIds.Add(accountId);

        await _events.PublishConversationCreatedAsync(
            conversation.ConversationId,
            memberIds);

        return StatusCode(
            StatusCodes.Status201Created,
            new ConversationResponse(
                conversation.ConversationId,
                "Group",
                title,
                null,
                MemberRole.Owner.ToString()));
    }

    [HttpGet("{conversationId:guid}")]
    public async Task<IActionResult> GetConversation(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var accountId = CurrentAccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var conversation = await _db.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
                .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId
                     && c.Members.Any(
                         m => m.AccountId == accountId),
                cancellationToken);

        if (conversation is null)
            return NotFound();

        return Ok(await BuildResponseAsync(conversation, accountId, cancellationToken));
    }

    [HttpPost("{conversationId:guid}/read")]
    public async Task<IActionResult> MarkAsRead(
        Guid conversationId,
        [FromBody] MarkReadRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        try
        {
            var result = await _statusService.MarkConversationAsReadAsync(
                conversationId,
                accountId,
                request?.MessageId,
                request?.UpToUtc,
                cancellationToken);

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

    [HttpPost("{conversationId:guid}/delivered")]
    public async Task<IActionResult> MarkAsDelivered(
        Guid conversationId,
        [FromBody] MarkDeliveredRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        try
        {
            var result = await _statusService.MarkMessagesDeliveredAsync(
                conversationId,
                accountId,
                request?.MessageIds,
                request?.UpToUtc,
                cancellationToken);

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
    }

    [HttpGet("{conversationId:guid}/pins")]
    public async Task<IActionResult> GetPinnedMessages(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        try
        {
            var pins = await _statusService.GetPinnedMessagesAsync(
                conversationId,
                accountId,
                cancellationToken);

            return Ok(pins);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{conversationId:guid}/pins/{messageId:guid}")]
    public async Task<IActionResult> PinMessage(
        Guid conversationId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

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

    [HttpDelete("{conversationId:guid}/pins/{messageId:guid}")]
    public async Task<IActionResult> UnpinMessage(
        Guid conversationId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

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

    public sealed record EncryptionMemberResponse(
        string AccountId,
        string Username,
        string Role);

    [HttpGet("{conversationId:guid}/encryption-members")]
    [ResponseCache(
        NoStore = true,
        Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetEncryptionMembers(
        Guid conversationId,
        CancellationToken ct)
    {
        var accountId = CurrentAccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            return Unauthorized();

        var conversation = await _db.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
                .ThenInclude(m => m.User)
            .SingleOrDefaultAsync(c =>
                c.ConversationId == conversationId &&
                c.Members.Any(m =>
                    m.AccountId == accountId), ct);

        if (conversation is null)
            return NotFound();

        var members = conversation.Members
            .OrderBy(m => m.AccountId)
            .Select(m => new EncryptionMemberResponse(
                m.AccountId,
                m.User.UserName,
                m.Role.ToString()))
            .ToArray();

        return Ok(members);
    }

    private async Task<ConversationResponse> BuildResponseAsync(
        Conversation conversation,
        string accountId,
        CancellationToken cancellationToken)
    {
        var otherUser = conversation.Members
            .FirstOrDefault(
                m => m.AccountId != accountId)?.User;

        var membership = conversation.Members
            .FirstOrDefault(
                m => m.AccountId == accountId);

        var targetAvatar = conversation.Type == ConversationType.Direct
            ? otherUser?.AvatarUrl
            : null;

        var unreadCount = await _statusService.GetUnreadCountAsync(
            conversation.ConversationId,
            accountId,
            membership?.LastReadAtUtc,
            cancellationToken);

        var pins = await _statusService.GetPinnedMessagesAsync(
            conversation.ConversationId,
            accountId,
            cancellationToken);

        var isTargetOnline = false;
        DateTime? targetLastSeen = null;
        var isBlockedByMe = false;
        var hasBlockedMe = false;

        if (conversation.Type == ConversationType.Direct && otherUser is not null)
        {
            isTargetOnline = _presenceTracker is not null &&
                             await _presenceTracker.IsUserOnlineAsync(otherUser.UserName);
            targetLastSeen = isTargetOnline
                ? DateTime.UtcNow
                : (_presenceTracker?.GetLastSeenAtUtc(otherUser.UserName) ?? otherUser.LastSeenAtUtc);

            (isBlockedByMe, hasBlockedMe) = await _blockService.GetBlockStateAsync(
                accountId,
                otherUser.AccountId,
                cancellationToken);
        }

        return new ConversationResponse(
            conversation.ConversationId,
            conversation.Type.ToString(),
            conversation.Type == ConversationType.Direct
                ? otherUser?.DisplayName ?? "Direct chat"
                : conversation.Title ?? "Group chat",
            conversation.Type == ConversationType.Direct
                ? otherUser?.UserName
                : null,
            membership?.Role.ToString(),
            targetAvatar,
            targetAvatar,
            unreadCount,
            membership?.LastReadAtUtc,
            membership?.LastReadMessageId,
            isTargetOnline,
            targetLastSeen,
            isBlockedByMe,
            hasBlockedMe,
            pins.Count,
            pins.FirstOrDefault());
    }
}

