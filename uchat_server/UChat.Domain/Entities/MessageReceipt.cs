namespace UChat.Domain.Entities;

// Per-user delivery/read receipt for a message (works for both plaintext Messages and E2EE deliveries)
public class MessageReceipt
{
    private MessageReceipt()
    {
    }

    public MessageReceipt(
        Guid conversationId,
        Guid messageId,
        string accountId,
        DateTime? deliveredAtUtc = null,
        DateTime? readAtUtc = null)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("ConversationId cannot be empty.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("MessageId cannot be empty.", nameof(messageId));
        }

        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new ArgumentException("AccountId cannot be null or whitespace.", nameof(accountId));
        }

        ConversationId = conversationId;
        MessageId = messageId;
        AccountId = accountId;
        DeliveredAtUtc = deliveredAtUtc;
        ReadAtUtc = readAtUtc;
    }

    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid MessageId { get; set; }
    public string AccountId { get; set; } = string.Empty;
    public DateTime? DeliveredAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }

    public Conversation Conversation { get; set; } = null!;
    public User User { get; set; } = null!;
}
