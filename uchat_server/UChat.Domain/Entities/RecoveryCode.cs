namespace UChat.Domain.Entities;

public sealed class RecoveryCode
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string AccountId { get; set; } = string.Empty;

    public string CodeHash { get; set; } = string.Empty;

    public DateTime? UsedAtUtc { get; set; }

    public User User { get; set; } = null!;
}
