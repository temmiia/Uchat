namespace UChat.Domain.Entities;

public sealed class UsedRefreshToken
{
    public string TokenHash { get; private init; } = string.Empty;

    public Guid SessionId { get; private init; }

    public DateTime UsedAtUtc { get; private init; }
        = DateTime.UtcNow;

    public AccountSession Session { get; private set; } = null!;

    private UsedRefreshToken()
    {
    }

    public UsedRefreshToken(Guid sessionId, string tokenHash)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("Invalid session ID.");

        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);

        SessionId = sessionId;
        TokenHash = tokenHash;
    }
}
