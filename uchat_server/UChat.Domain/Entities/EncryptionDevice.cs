namespace UChat.Domain.Entities;

public sealed class EncryptionDevice
{
    public Guid DeviceId { get; set; }

    public string AccountId { get; set; } = string.Empty;

    public string DeviceName { get; set; } = string.Empty;

    public string IdentityPublicKey { get; set; } = string.Empty;

    public string AgreementPublicKey { get; set; } = string.Empty;

    public string AgreementSignature { get; set; } = string.Empty;

    public int ProtocolVersion { get; set; } = 1;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? RevokedAtUtc { get; set; }

    public User User { get; set; } = null!;
}
