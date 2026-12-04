using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using UChat.Infrastructure.Data;
using UChat.Application.Messages;
using UChat.Application.Users;
using UChat.Domain.Enums;
using UChat.Server.Services;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace UChat.Server.Hubs;

[Authorize]
public sealed class ChatHub : Hub
{
    private readonly AppDbContext _dbContext;
    private readonly MessageService _messageService;
    private readonly ChatEventPublisher _eventPublisher;
    private readonly UserPresenceTracker _presenceTracker;
    private readonly UserBlockService _blockService;
    private readonly MessageStatusService _statusService;
    private readonly TypingTracker _typingTracker;
    private readonly ILogger<ChatHub> _logger;

    public ChatHub(
        AppDbContext dbContext,
        MessageService messageService,
        ChatEventPublisher eventPublisher,
        UserPresenceTracker presenceTracker,
        ILogger<ChatHub> logger,
        UserBlockService? blockService = null,
        MessageStatusService? statusService = null,
        TypingTracker? typingTracker = null)
    {
        _dbContext = dbContext;
        _messageService = messageService;
        _eventPublisher = eventPublisher;
        _presenceTracker = presenceTracker;
        _logger = logger;
        _blockService = blockService ?? new UserBlockService(dbContext);
        _statusService = statusService ?? new MessageStatusService(dbContext, eventPublisher);
        _typingTracker = typingTracker ?? new TypingTracker();
    }

    private string? AccountId =>
        Context.User?.FindFirstValue(
            JwtRegisteredClaimNames.Sub)
        ?? Context.User?.FindFirstValue(
            ClaimTypes.NameIdentifier);

    private string? UserName =>
        Context.User?.FindFirstValue(
            JwtRegisteredClaimNames.UniqueName)
        ?? Context.User?.FindFirstValue(
            ClaimTypes.Name)
        ?? Context.User?.FindFirstValue(
            "unique_name")
        ?? Context.User?.Identity?.Name;

    private void EnsurePlaintextAllowed()
    {
        var services = Context.GetHttpContext()?.RequestServices
            ?? throw new HubException(
                PlaintextMessagePolicy.Error);

        if (!PlaintextMessagePolicy.IsAllowed(
                services.GetRequiredService<IConfiguration>(),
                services.GetRequiredService<IWebHostEnvironment>()))
        {
            throw new HubException(
                PlaintextMessagePolicy.Error);
        }
    }

    private void EnsureNotExpired()
    {
        var expiration = Context.User?.FindFirstValue(
            JwtRegisteredClaimNames.Exp);

        if (!long.TryParse(
                expiration,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var expiresAt) ||
            expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            _logger.LogWarning(
                "Security event: expired or invalid JWT for connection {ConnectionId}",
                Context.ConnectionId);

            Context.Abort();

            throw new HubException(
                "Authentication token has expired or is invalid.");
        }
    }

    public override async Task OnConnectedAsync()
    {
        EnsureNotExpired();
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId))
        {
            _logger.LogWarning("Unauthenticated SignalR connection attempt aborted: {ConnectionId}", Context.ConnectionId);
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            GetAccountGroup(accountId),
            Context.ConnectionAborted);

        var now = DateTime.UtcNow;
        await UpdateUserLastSeenAsync(accountId, now, Context.ConnectionAborted);

        var username = UserName;
        if (!string.IsNullOrWhiteSpace(username))
        {
            var isFirst = await _presenceTracker.TrackConnectionAsync(username, Context.ConnectionId);
            if (isFirst)
            {
                await _eventPublisher.PublishUserPresenceChangedAsync(
                    username,
                    true,
                    Context.ConnectionAborted);

                await _eventPublisher.PublishUserPresenceUpdatedAsync(
                    new UserPresenceResponse(accountId, username, true, now),
                    Context.ConnectionAborted);
            }
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var accountId = AccountId;
        var username = UserName;

        var activeTypingConversations = _typingTracker.ClearConnection(Context.ConnectionId);
        if (!string.IsNullOrWhiteSpace(accountId) &&
            !string.IsNullOrWhiteSpace(username) &&
            activeTypingConversations.Count > 0)
        {
            foreach (var convId in activeTypingConversations)
            {
                try
                {
                    var otherMemberIds = await _dbContext.Members
                        .AsNoTracking()
                        .Where(m => m.ConversationId == convId && m.AccountId != accountId)
                        .Select(m => m.AccountId)
                        .ToListAsync(CancellationToken.None);

                    await _eventPublisher.PublishUserTypingAsync(
                        convId,
                        accountId,
                        username,
                        null,
                        false,
                        otherMemberIds,
                        CancellationToken.None);
                }
                catch
                {
                    // Ignore typing cleanup failures during abrupt disconnect
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            var isLast = await _presenceTracker.UntrackConnectionAsync(username, Context.ConnectionId);
            if (isLast)
            {
                var now = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(accountId))
                {
                    await UpdateUserLastSeenAsync(accountId, now, CancellationToken.None);
                }

                await _eventPublisher.PublishUserPresenceChangedAsync(
                    username,
                    false,
                    CancellationToken.None);

                if (!string.IsNullOrWhiteSpace(accountId))
                {
                    await _eventPublisher.PublishUserPresenceUpdatedAsync(
                        new UserPresenceResponse(accountId, username, false, now),
                        CancellationToken.None);
                }
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public Task<IReadOnlyList<string>> GetOnlineUsers()
    {
        EnsureNotExpired();
        return _presenceTracker.GetOnlineUsersAsync();
    }

    public async Task<UserPresenceResponse?> GetUserPresence(string username)
    {
        EnsureNotExpired();
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var normalized = username.Trim().TrimStart('@').ToUpperInvariant();
        var user = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName.ToUpper() == normalized, Context.ConnectionAborted);

        if (user is null)
        {
            return null;
        }

        var isOnline = await _presenceTracker.IsUserOnlineAsync(user.UserName);
        var lastSeen = isOnline
            ? DateTime.UtcNow
            : (_presenceTracker.GetLastSeenAtUtc(user.UserName) ?? user.LastSeenAtUtc);

        return new UserPresenceResponse(user.AccountId, user.UserName, isOnline, lastSeen);
    }

    public async Task<IReadOnlyList<UserPresenceResponse>> GetOnlineUsersWithLastSeen()
    {
        EnsureNotExpired();
        var onlineUsernames = await _presenceTracker.GetOnlineUsersAsync();
        if (onlineUsernames.Count == 0)
        {
            return Array.Empty<UserPresenceResponse>();
        }

        var normalized = onlineUsernames.Select(u => u.ToUpperInvariant()).ToArray();
        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => normalized.Contains(u.UserName.ToUpper()))
            .ToListAsync(Context.ConnectionAborted);

        return users
            .Select(u => new UserPresenceResponse(u.AccountId, u.UserName, true, DateTime.UtcNow))
            .ToList();
    }

    public static string GetAccountGroup(string accountId)
    {
        return $"account:{accountId}";
    }

    public static string GetConversationGroup(
        Guid conversationId)
    {
        return $"conversation:{conversationId:D}";
    }

    public async Task JoinConversation(
        Guid conversationId)
    {
        EnsureNotExpired();
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            throw new HubException("Unauthorized.");

        if (conversationId == Guid.Empty)
            throw new HubException("Invalid conversation ID.");

        var isMember = await _dbContext.Members
            .AsNoTracking()
            .AnyAsync(
                m => m.ConversationId == conversationId
                     && m.AccountId == accountId,
                Context.ConnectionAborted);

        if (!isMember)
        {
            _logger.LogWarning("Security event: SignalR JoinConversation denied for Account {AccountId} to {ConversationId}", accountId, conversationId);
            throw new HubException(
                "Access denied to this conversation.");
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            GetConversationGroup(conversationId),
            Context.ConnectionAborted);

        _logger.LogInformation("Account {AccountId} joined conversation {ConversationId}", accountId, conversationId);
    }

    public async Task LeaveConversation(
        Guid conversationId)
    {
        EnsureNotExpired();
        await Groups.RemoveFromGroupAsync(
            Context.ConnectionId,
            GetConversationGroup(conversationId));

        _logger.LogInformation("Account {AccountId} left conversation {ConversationId}", AccountId, conversationId);
    }

    public Task SendMessage(
        Guid conversationId,
        string content,
        string? clientMessageId = null,
        DateTime? createdAtUtc = null)
    {
        return SendMessageCoreAsync(
            conversationId,
            content,
            clientMessageId,
            createdAtUtc,
            replyToMessageId: null);
    }

    public Task SendReplyMessage(
        Guid conversationId,
        string content,
        Guid replyToMessageId,
        string? clientMessageId = null,
        DateTime? createdAtUtc = null)
    {
        return SendMessageCoreAsync(
            conversationId,
            content,
            clientMessageId,
            createdAtUtc,
            replyToMessageId: replyToMessageId);
    }

    private async Task SendMessageCoreAsync(
        Guid conversationId,
        string content,
        string? clientMessageId,
        DateTime? createdAtUtc,
        Guid? replyToMessageId)
    {
        EnsureNotExpired();
        EnsurePlaintextAllowed();
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            throw new HubException("Unauthorized.");

        if (conversationId == Guid.Empty)
            throw new HubException("Invalid conversation ID.");

        if (string.IsNullOrWhiteSpace(content))
            throw new HubException("Message cannot be empty.");

        if (content.Length > 4000)
            throw new HubException(
                "Message cannot exceed 4000 characters.");

        if (clientMessageId is { Length: > 128 })
            throw new HubException(
                "Client message ID is too long.");

        var conversation = await _dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
            .FirstOrDefaultAsync(c => c.ConversationId == conversationId, Context.ConnectionAborted);

        var memberIds = conversation?.Members
            .Select(m => m.AccountId)
            .ToList() ?? [];

        if (!memberIds.Contains(accountId))
        {
            _logger.LogWarning("Security event: SignalR SendMessage denied for Account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            throw new HubException(
                "Access denied to this conversation.");
        }

        if (conversation!.Type == ConversationType.Direct)
        {
            var otherAccountId = memberIds.FirstOrDefault(id => id != accountId);
            if (!string.IsNullOrWhiteSpace(otherAccountId) &&
                await _blockService.IsBlockedBetweenAsync(accountId, otherAccountId, Context.ConnectionAborted))
            {
                throw new HubException($"{UserBlockService.BlockedErrorCode}: {UserBlockService.BlockedErrorMessage}");
            }
        }

        try
        {
            var (response, isDuplicate) =
                await _messageService.SaveMessageAsync(
                    conversationId,
                    accountId,
                    content,
                    clientMessageId,
                    createdAtUtc,
                    Context.ConnectionAborted,
                    replyToMessageId);

            if (isDuplicate)
                return;

            var messageEntity = await _dbContext.Messages
                .AsNoTracking()
                .Include(m => m.Sender)
                .Include(m => m.ReplyToMessage)
                    .ThenInclude(r => r!.Sender)
                .FirstOrDefaultAsync(
                    m => m.MessageId == response.MessageId,
                    Context.ConnectionAborted);

            if (messageEntity is null)
                return;

            await _eventPublisher.PublishMessageCreatedAsync(
                messageEntity,
                memberIds,
                Context.ConnectionAborted);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public Task StartTyping(Guid conversationId) =>
        SendTyping(conversationId, true);

    public Task StopTyping(Guid conversationId) =>
        SendTyping(conversationId, false);

    public async Task SendTyping(Guid conversationId, bool isTyping)
    {
        EnsureNotExpired();
        var accountId = AccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        if (conversationId == Guid.Empty)
        {
            throw new HubException("Invalid conversation ID.");
        }

        var conversation = await _dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
                .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(c => c.ConversationId == conversationId, Context.ConnectionAborted);

        if (conversation is null)
        {
            throw new HubException("Access denied to this conversation.");
        }

        var selfMember = conversation.Members
            .FirstOrDefault(m => m.AccountId == accountId);

        if (selfMember is null)
        {
            throw new HubException("Access denied to this conversation.");
        }

        var otherMemberIds = conversation.Members
            .Select(m => m.AccountId)
            .Where(id => id != accountId)
            .ToList();

        if (conversation.Type == ConversationType.Direct && otherMemberIds.Count == 1)
        {
            if (await _blockService.IsBlockedBetweenAsync(accountId, otherMemberIds[0], Context.ConnectionAborted))
            {
                return;
            }
        }

        _typingTracker.SetTyping(Context.ConnectionId, conversationId, isTyping);

        var username = UserName ?? selfMember.User?.UserName ?? accountId;
        var displayName = selfMember.User?.DisplayName;

        await _eventPublisher.PublishUserTypingAsync(
            conversationId,
            accountId,
            username,
            displayName,
            isTyping,
            otherMemberIds,
            Context.ConnectionAborted);
    }

    public async Task MarkConversationAsRead(
        Guid conversationId,
        Guid? upToMessageId = null)
    {
        EnsureNotExpired();
        var accountId = AccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        try
        {
            await _statusService.MarkConversationAsReadAsync(
                conversationId,
                accountId,
                upToMessageId,
                ct: Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task MarkMessagesDelivered(
        Guid conversationId,
        Guid[]? messageIds = null)
    {
        EnsureNotExpired();
        var accountId = AccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        try
        {
            await _statusService.MarkMessagesDeliveredAsync(
                conversationId,
                accountId,
                messageIds,
                ct: Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task<PinnedMessageResponse> PinMessage(
        Guid conversationId,
        Guid messageId)
    {
        EnsureNotExpired();
        var accountId = AccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        try
        {
            return await _statusService.PinMessageAsync(
                conversationId,
                messageId,
                accountId,
                Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task UnpinMessage(
        Guid conversationId,
        Guid messageId)
    {
        EnsureNotExpired();
        var accountId = AccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        try
        {
            await _statusService.UnpinMessageAsync(
                conversationId,
                messageId,
                accountId,
                Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task EditMessage(
        Guid conversationId,
        Guid messageId,
        string newContent)
    {
        EnsureNotExpired();
        EnsurePlaintextAllowed();
        var accountId = Context.User?.FindFirst(
            JwtRegisteredClaimNames.Sub)?.Value;

        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        if (conversationId == Guid.Empty)
        {
            throw new HubException("Invalid conversation ID.");
        }

        var isMember = await _dbContext.Members
            .AsNoTracking()
            .AnyAsync(member =>
                member.ConversationId == conversationId &&
                member.AccountId == accountId,
                Context.ConnectionAborted);

        if (!isMember)
        {
            _logger.LogWarning("Security event: SignalR EditMessage denied for Account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            throw new HubException("Access denied to this conversation.");
        }

        try
        {
            var response = await _messageService.EditMessageAsync(
                conversationId,
                messageId,
                accountId,
                newContent,
                Context.ConnectionAborted);

            var messageEntity = await _dbContext.Messages
                .AsNoTracking()
                .Include(m => m.Sender)
                .Include(m => m.ReplyToMessage)
                    .ThenInclude(r => r!.Sender)
                .FirstOrDefaultAsync(m => m.MessageId == response.MessageId, Context.ConnectionAborted);

            if (messageEntity is not null)
            {
                await _eventPublisher.PublishMessageEditedAsync(
                    messageEntity,
                    Context.ConnectionAborted);
            }
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task DeleteMessage(
        Guid conversationId,
        Guid messageId)
    {
        EnsureNotExpired();
        EnsurePlaintextAllowed();
        var accountId = Context.User?.FindFirst(
            JwtRegisteredClaimNames.Sub)?.Value;

        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        if (conversationId == Guid.Empty)
        {
            throw new HubException("Invalid conversation ID.");
        }

        var isMember = await _dbContext.Members
            .AsNoTracking()
            .AnyAsync(member =>
                member.ConversationId == conversationId &&
                member.AccountId == accountId,
                Context.ConnectionAborted);

        if (!isMember)
        {
            _logger.LogWarning("Security event: SignalR DeleteMessage denied for Account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            throw new HubException("Access denied to this conversation.");
        }

        try
        {
            await _messageService.DeleteMessageAsync(
                conversationId,
                messageId,
                accountId,
                Context.ConnectionAborted);

            await _statusService.RemovePinOnMessageDeleteAsync(
                conversationId,
                messageId,
                Context.ConnectionAborted);

            await _eventPublisher.PublishMessageDeletedAsync(
                conversationId,
                messageId,
                Context.ConnectionAborted);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task<IReadOnlyList<MessageResponse>>
        GetMessages(
            Guid conversationId,
            int limit = 50,
            DateTime? beforeUtc = null,
            DateTime? afterUtc = null)
    {
        EnsureNotExpired();
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId))
            throw new HubException("Unauthorized.");

        if (conversationId == Guid.Empty)
            throw new HubException("Invalid conversation ID.");

        var isMember = await _dbContext.Members
            .AsNoTracking()
            .AnyAsync(
                m => m.ConversationId == conversationId
                     && m.AccountId == accountId,
                Context.ConnectionAborted);

        if (!isMember)
        {
            _logger.LogWarning("Security event: SignalR GetMessages denied for Account {AccountId} to conversation {ConversationId}", accountId, conversationId);
            throw new HubException(
                "Access denied to this conversation.");
        }

        var messages = await _messageService.GetMessagesAsync(
            conversationId,
            limit,
            beforeUtc,
            afterUtc,
            Context.ConnectionAborted);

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
                ct: Context.ConnectionAborted);
        }

        return messages;
    }

    private async Task UpdateUserLastSeenAsync(
        string accountId,
        DateTime timestampUtc,
        CancellationToken ct)
    {
        try
        {
            var user = await _dbContext.Users
                .FirstOrDefaultAsync(u => u.AccountId == accountId, ct);

            if (user is not null)
            {
                user.LastSeenAtUtc = timestampUtc;
                await _dbContext.SaveChangesAsync(ct);
            }
        }
        catch
        {
            // Ignore DB update errors if context is disposed or non-persisted during disconnect/test cleanup
        }
    }

    public async Task<IReadOnlyList<MessageDateGroupResponse>>
    GetGroupedMessages(
        Guid conversationId,
        string? timeZoneId,
        int limit = 50,
        DateTime? beforeUtc = null,
        DateTime? afterUtc = null)
    {
        EnsureNotExpired();
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new HubException("Unauthorized.");
        }

        if (conversationId == Guid.Empty)
        {
            throw new HubException("Invalid conversation ID.");
        }

        var isMember = await _dbContext.Members
            .AsNoTracking()
            .AnyAsync(
                member =>
                    member.ConversationId == conversationId &&
                    member.AccountId == accountId,
                Context.ConnectionAborted);

        if (!isMember)
        {
            throw new HubException(
                "Access denied to this conversation.");
        }

        try
        {
            return await _messageService.GetGroupedMessagesAsync(
                conversationId,
                timeZoneId,
                limit,
                beforeUtc,
                afterUtc,
                Context.ConnectionAborted);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
    }
}

