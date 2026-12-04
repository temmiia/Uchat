namespace UChat.Domain.Entities;

public sealed class EncryptionPreKey
{
    public Guid DeviceId { get; set; }

    public Guid KeyId { get; set; }

    public string PublicKey { get; set; } = string.Empty;

    public string Signature { get; set; } = string.Empty;

    public bool IsOneTime { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? ConsumedAtUtc { get; set; }

    public EncryptionDevice Device { get; set; } = null!;
}
