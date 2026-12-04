using UChat.Application.Abstractions;
using UChat.Domain.Entities;

namespace UChat.Application.Messages;

public sealed class MessageService
{
    private readonly IMessageRepository _messageRepository;

    public MessageService(IMessageRepository messageRepository)
    {
        _messageRepository = messageRepository;
    }

    public async Task<(MessageResponse Message, bool IsDuplicate)> SaveMessageAsync(
        Guid conversationId,
        string senderAccountId,
        string content,
        string? clientMessageId = null,
        DateTime? clientCreatedAtUtc = null,
        CancellationToken cancellationToken = default,
        Guid? replyToMessageId = null)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (string.IsNullOrWhiteSpace(senderAccountId))
        {
            throw new ArgumentException("Sender account ID is required.", nameof(senderAccountId));
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Message cannot be empty.", nameof(content));
        }

        if (content.Length > 4000)
        {
            throw new ArgumentException("Message cannot exceed 4000 characters.", nameof(content));
        }

        if (clientMessageId is { Length: > 128 })
        {
            throw new ArgumentException("Client message ID is too long.", nameof(clientMessageId));
        }

        // 1. Idempotency check: if clientMessageId is supplied, check if already processed
        if (!string.IsNullOrWhiteSpace(clientMessageId))
        {
            var existing = await _messageRepository.GetByClientMessageIdAsync(
                conversationId,
                senderAccountId,
                clientMessageId,
                cancellationToken);

            if (existing is not null)
            {
                // Message with this clientMessageId was already persisted. Return existing without duplication.
                return (ToResponse(existing), true);
            }
        }

        // Validate reply target belongs to the same conversation and is not deleted
        if (replyToMessageId.HasValue)
        {
            if (replyToMessageId.Value == Guid.Empty)
            {
                throw new ArgumentException("Invalid reply target message ID.", nameof(replyToMessageId));
            }

            var target = await _messageRepository.GetByIdAsync(replyToMessageId.Value, cancellationToken);
            if (target is null || target.ConversationId != conversationId)
            {
                throw new KeyNotFoundException("Reply target message was not found in this conversation.");
            }

            if (target.IsDeleted)
            {
                throw new InvalidOperationException("Cannot reply to a deleted message.");
            }
        }

        // 2. Offline timestamp support: preserve client's creation timestamp if provided (prevent future dates)
        var serverNow = DateTime.UtcNow;
        var createdAt = clientCreatedAtUtc.HasValue && clientCreatedAtUtc.Value <= serverNow.AddMinutes(5)
            ? clientCreatedAtUtc.Value
            : serverNow;

        var message = new Message(
            conversationId,
            senderAccountId,
            content,
            clientMessageId,
            createdAtUtc: createdAt,
            replyToMessageId: replyToMessageId)
        {
            ServerReceivedAtUtc = serverNow
        };

        var inserted = await _messageRepository.CreateAsync(message, cancellationToken);
        if (!inserted && !string.IsNullOrWhiteSpace(clientMessageId))
        {
            // If duplicate was detected concurrently, retrieve and return the existing record
            var existing = await _messageRepository.GetByClientMessageIdAsync(
                conversationId,
                senderAccountId,
                clientMessageId,
                cancellationToken);

            if (existing is not null)
            {
                return (ToResponse(existing), true);
            }
        }

        var savedMessage = await _messageRepository.GetByIdAsync(
    message.MessageId,
    cancellationToken);

        return (ToResponse(savedMessage ?? message), false);
    }

    public async Task<IReadOnlyList<MessageResponse>> GetMessagesAsync(
        Guid conversationId,
        int limit = 50,
        DateTime? beforeUtc = null,
        DateTime? afterUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (limit is <= 0 or > 100)
        {
            limit = 50;
        }

        var messages = await _messageRepository.GetByConversationIdAsync(
            conversationId,
            limit,
            beforeUtc,
            afterUtc,
            cancellationToken);

        return messages.Select(ToResponse).ToList();
    }

    public async Task<IReadOnlyList<MessageDateGroupResponse>>
    GetGroupedMessagesAsync(
        Guid conversationId,
        string? timeZoneId = null,
        int limit = 50,
        DateTime? beforeUtc = null,
        DateTime? afterUtc = null,
        CancellationToken cancellationToken = default)
    {
        var timeZone = MessageDateGrouper.ResolveTimeZone(
            timeZoneId);

        var messages = await GetMessagesAsync(
            conversationId,
            limit,
            beforeUtc,
            afterUtc,
            cancellationToken);

        return MessageDateGrouper.Group(
            messages,
            timeZone);
    }

    public async Task<MessageResponse?> GetByIdAsync(
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var message = await _messageRepository.GetByIdAsync(messageId, cancellationToken);
        return message is null ? null : ToResponse(message);
    }

    public async Task<MessageResponse> EditMessageAsync(
        Guid conversationId,
        Guid messageId,
        string editorAccountId,
        string newContent,
        CancellationToken cancellationToken = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message ID.", nameof(messageId));
        }

        if (string.IsNullOrWhiteSpace(editorAccountId))
        {
            throw new ArgumentException("Editor account ID is required.", nameof(editorAccountId));
        }

        if (string.IsNullOrWhiteSpace(newContent))
        {
            throw new ArgumentException("Message content cannot be empty.", nameof(newContent));
        }

        if (newContent.Length > 4000)
        {
            throw new ArgumentException("Message cannot exceed 4000 characters.", nameof(newContent));
        }

        var message = await _messageRepository.GetByIdAsync(messageId, cancellationToken);
        if (message is null || message.ConversationId != conversationId)
        {
            throw new KeyNotFoundException("Message was not found in this conversation.");
        }

        if (message.IsDeleted)
        {
            throw new InvalidOperationException("Cannot edit a deleted message.");
        }

        if (message.SenderAccountId != editorAccountId)
        {
            throw new UnauthorizedAccessException("You can only edit your own messages.");
        }

        message.EditContent(newContent);
        await _messageRepository.UpdateAsync(message, cancellationToken);

        return ToResponse(message);
    }

    public async Task DeleteMessageAsync(
        Guid conversationId,
        Guid messageId,
        string requesterAccountId,
        CancellationToken cancellationToken = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message ID.", nameof(messageId));
        }

        if (string.IsNullOrWhiteSpace(requesterAccountId))
        {
            throw new ArgumentException("Requester account ID is required.", nameof(requesterAccountId));
        }

        var message = await _messageRepository.GetByIdAsync(messageId, cancellationToken);
        if (message is null || message.ConversationId != conversationId)
        {
            throw new KeyNotFoundException("Message was not found in this conversation.");
        }

        if (message.SenderAccountId != requesterAccountId)
        {
            throw new UnauthorizedAccessException("You can only delete your own messages.");
        }

        if (message.IsDeleted)
        {
            return;
        }

        message.MarkAsDeleted();
        await _messageRepository.UpdateAsync(message, cancellationToken);
    }

    private static MessageResponse ToResponse(Message m) =>
        new(
            m.MessageId,
            m.ConversationId,
            m.SenderAccountId,
            m.Content,
            m.CreatedAtUtc,
            m.EditedAtUtc,
            m.ClientMessageId,
            m.ServerReceivedAtUtc,
            m.Sender?.DisplayName,
            m.Sender?.AvatarUrl,
            m.ReplyToMessageId,
            m.ReplyToMessage is null
                ? null
                : new ReplyPreviewResponse(
                    m.ReplyToMessage.MessageId,
                    m.ReplyToMessage.SenderAccountId,
                    m.ReplyToMessage.Sender?.DisplayName,
                    m.ReplyToMessage.IsDeleted ? string.Empty : m.ReplyToMessage.Content,
                    m.ReplyToMessage.IsDeleted,
                    m.ReplyToMessage.CreatedAtUtc),
            m.GetDeliveryStatus().ToString(),
            m.DeliveredAtUtc,
            m.ReadAtUtc);
}
