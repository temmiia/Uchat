namespace UChat.Domain.Entities;

public sealed class AccountSession
{
    public Guid SessionId { get; private init; } = Guid.NewGuid();

    public string AccountId { get; private init; } = string.Empty;

    public string DeviceName { get; set; } = string.Empty;

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    public string RefreshTokenHash { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private init; } = DateTime.UtcNow;

    public DateTime LastActivityAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    public User User { get; private set; } = null!;

    private AccountSession()
    {
    }

    public AccountSession(
        string accountId,
        string deviceName,
        string refreshTokenHash,
        DateTime expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshTokenHash);

        if (expiresAtUtc <= DateTime.UtcNow)
            throw new ArgumentException("Invalid session expiration.");

        AccountId = accountId;
        DeviceName = deviceName;
        RefreshTokenHash = refreshTokenHash;
        ExpiresAtUtc = expiresAtUtc;
    }

    public bool IsActive(DateTime utcNow)
    {
        return RevokedAtUtc is null &&
               ExpiresAtUtc > utcNow;
    }

    public void Revoke()
    {
        RevokedAtUtc ??= DateTime.UtcNow;
    }
}
