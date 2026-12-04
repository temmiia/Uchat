namespace UChat.Domain.Entities;

public sealed class AccountSecurity
{
    public string AccountId { get; set; } = string.Empty;

    public bool TwoFactorEnabled { get; set; }

    public string? ProtectedSecret { get; set; }

    public string? PendingSecret { get; set; }

    public DateTime? PendingExpiresAtUtc { get; set; }

    public long LastUsedTimeStep { get; set; } = -1;

    public User User { get; set; } = null!;
}
