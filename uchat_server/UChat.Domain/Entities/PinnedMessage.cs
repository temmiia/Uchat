namespace UChat.Domain.Entities;

// Represents a message pinned inside a conversation (supports both server Messages and E2EE MessageIds)
public class PinnedMessage
{
    private PinnedMessage()
    {
    }

    public PinnedMessage(
        Guid conversationId,
        Guid messageId,
        string pinnedByAccountId,
        Guid? pinId = null)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("ConversationId cannot be empty.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("MessageId cannot be empty.", nameof(messageId));
        }

        if (string.IsNullOrWhiteSpace(pinnedByAccountId))
        {
            throw new ArgumentException("PinnedByAccountId cannot be null or whitespace.", nameof(pinnedByAccountId));
        }

        PinId = pinId ?? Guid.NewGuid();
        ConversationId = conversationId;
        MessageId = messageId;
        PinnedByAccountId = pinnedByAccountId;
        PinnedAtUtc = DateTime.UtcNow;
    }

    public Guid PinId { get; private init; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Guid MessageId { get; set; }
    public string PinnedByAccountId { get; set; } = string.Empty;
    public DateTime PinnedAtUtc { get; private init; } = DateTime.UtcNow;

    public Conversation Conversation { get; set; } = null!;
    public User PinnedBy { get; set; } = null!;
}
