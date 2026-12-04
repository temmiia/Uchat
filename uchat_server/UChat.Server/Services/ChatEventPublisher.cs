using Microsoft.AspNetCore.SignalR;
using UChat.Application.Users;
using UChat.Domain.Entities;
using UChat.Server.Hubs;

namespace UChat.Server.Services;

public sealed class ChatEventPublisher
{
    private readonly IHubContext<ChatHub> _hubContext;

    public ChatEventPublisher(
        IHubContext<ChatHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public Task PublishMessageCreatedAsync(
        Message message,
        IReadOnlyList<string> accountIds,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .Users(accountIds)
            .SendAsync(
                "MessageCreated",
                CreateMessagePayload(message),
                cancellationToken);
    }

    public Task PublishMessageEditedAsync(
        Message message,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .Group(ChatHub.GetConversationGroup(
                message.ConversationId))
            .SendAsync(
                "MessageEdited",
                CreateMessagePayload(message),
                cancellationToken);
    }

    public Task PublishMessageDeletedAsync(
        Guid conversationId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .Group(ChatHub.GetConversationGroup(
                conversationId))
            .SendAsync(
                "MessageDeleted",
                new
                {
                    ConversationId = conversationId,
                    MessageId = messageId
                },
                cancellationToken);
    }

    public Task PublishConversationCreatedAsync(
        Guid conversationId,
        IReadOnlyList<string> accountIds,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .Users(accountIds)
            .SendAsync(
                "ConversationCreated",
                conversationId,
                cancellationToken);
    }

    public Task PublishUserPresenceChangedAsync(
        string username,
        bool isOnline,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients.All
            .SendAsync(
                "UserPresenceChanged",
                username,
                isOnline,
                cancellationToken);
    }

    public Task PublishUserPresenceUpdatedAsync(
        UserPresenceResponse presence,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients.All
            .SendAsync(
                "UserPresenceUpdated",
                presence,
                cancellationToken);
    }

    public Task PublishUserProfileUpdatedAsync(
        UserProfileResponse profile,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients.All
            .SendAsync(
                "UserProfileUpdated",
                profile,
                cancellationToken);
    }

    public Task PublishUserTypingAsync(
        Guid conversationId,
        string accountId,
        string username,
        string? displayName,
        bool isTyping,
        IReadOnlyList<string> recipientAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (recipientAccountIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _hubContext.Clients
            .Users(recipientAccountIds)
            .SendAsync(
                "UserTyping",
                new
                {
                    ConversationId = conversationId,
                    AccountId = accountId,
                    Username = username,
                    DisplayName = displayName,
                    IsTyping = isTyping,
                    TimestampUtc = DateTime.UtcNow
                },
                cancellationToken);
    }

    public Task PublishMessageStatusChangedAsync(
        Guid conversationId,
        Guid messageId,
        string status,
        DateTime timestampUtc,
        string actorAccountId,
        IReadOnlyList<string> recipientAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (recipientAccountIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _hubContext.Clients
            .Users(recipientAccountIds)
            .SendAsync(
                "MessageStatusChanged",
                new
                {
                    ConversationId = conversationId,
                    MessageId = messageId,
                    Status = status,
                    TimestampUtc = timestampUtc,
                    ActorAccountId = actorAccountId
                },
                cancellationToken);
    }

    public Task PublishMessagesReadAsync(
        Guid conversationId,
        string readerAccountId,
        Guid? lastReadMessageId,
        DateTime readAtUtc,
        IReadOnlyList<Guid> messageIds,
        IReadOnlyList<string> recipientAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (recipientAccountIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _hubContext.Clients
            .Users(recipientAccountIds)
            .SendAsync(
                "MessagesRead",
                new
                {
                    ConversationId = conversationId,
                    ReaderAccountId = readerAccountId,
                    LastReadMessageId = lastReadMessageId,
                    ReadAtUtc = readAtUtc,
                    MessageIds = messageIds
                },
                cancellationToken);
    }

    public Task PublishUnreadCountChangedAsync(
        Guid conversationId,
        int unreadCount,
        string accountId,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .User(accountId)
            .SendAsync(
                "UnreadCountChanged",
                new
                {
                    ConversationId = conversationId,
                    UnreadCount = unreadCount
                },
                cancellationToken);
    }

    public Task PublishMessagePinnedAsync(
        PinnedMessageResponse pin,
        IReadOnlyList<string> memberAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (memberAccountIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _hubContext.Clients
            .Users(memberAccountIds)
            .SendAsync(
                "MessagePinned",
                pin,
                cancellationToken);
    }

    public Task PublishMessageUnpinnedAsync(
        Guid conversationId,
        Guid messageId,
        string actorAccountId,
        IReadOnlyList<string> memberAccountIds,
        CancellationToken cancellationToken = default)
    {
        if (memberAccountIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _hubContext.Clients
            .Users(memberAccountIds)
            .SendAsync(
                "MessageUnpinned",
                new
                {
                    ConversationId = conversationId,
                    MessageId = messageId,
                    ActorAccountId = actorAccountId
                },
                cancellationToken);
    }

    public Task PublishUserBlockChangedAsync(
        string blockerAccountId,
        string targetAccountId,
        string targetUsername,
        bool isBlocked,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .User(blockerAccountId)
            .SendAsync(
                "UserBlockChanged",
                new
                {
                    TargetAccountId = targetAccountId,
                    TargetUsername = targetUsername,
                    IsBlocked = isBlocked
                },
                cancellationToken);
    }

    private static object CreateMessagePayload(
        Message message)
    {
        return new
        {
            message.MessageId,
            message.ConversationId,
            message.SenderAccountId,

            SenderDisplayName = message.Sender?.DisplayName,
            SenderAvatarUrl = message.Sender?.AvatarUrl,

            message.Content,
            message.CreatedAtUtc,
            message.EditedAtUtc,
            message.ServerReceivedAtUtc,
            message.ClientMessageId,
            message.ReplyToMessageId,
            ReplyTo = message.ReplyToMessage is null
                ? null
                : new
                {
                    message.ReplyToMessage.MessageId,
                    message.ReplyToMessage.SenderAccountId,
                    SenderDisplayName = message.ReplyToMessage.Sender?.DisplayName,
                    Content = message.ReplyToMessage.IsDeleted ? string.Empty : message.ReplyToMessage.Content,
                    message.ReplyToMessage.IsDeleted,
                    message.ReplyToMessage.CreatedAtUtc
                },
            Status = message.GetDeliveryStatus().ToString(),
            message.DeliveredAtUtc,
            message.ReadAtUtc
        };
    }
}
