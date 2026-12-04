namespace UChat.Domain.Entities;

public sealed class EncryptionSessionBinding
{
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class EncryptionBindingChallenge
{
    public Guid ChallengeId { get; set; }
    public Guid SessionId { get; set; }
    public Guid DeviceId { get; set; }

    public string Nonce { get; set; } = "";

    public DateTime ExpiresAtUtc { get; set; }
}

public sealed class EncryptedDelivery
{
    public long Id { get; set; }

    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid SenderDeviceId { get; set; }
    public Guid RecipientDeviceId { get; set; }

    public string Payload { get; set; } = "";
    public string PayloadHash { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
}
