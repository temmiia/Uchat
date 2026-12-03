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
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients
            .Group(ChatHub.GetConversationGroup(
                message.ConversationId))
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
        string first,
        string second,
        Guid conversationId)
    {
        return _hubContext.Clients
            .Users(new[] { first, second })
            .SendAsync(
                "ConversationCreated",
                conversationId);
    }

    public Task PublishConversationActivityAsync(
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
            message.ClientMessageId
        };
    }
}
