namespace UChat.Application.Auth;

public sealed record AccountSessionResponse(
    Guid SessionId,
    string DeviceName,
    string? IpAddress,
    string? UserAgent,
    DateTime CreatedAtUtc,
    DateTime LastActivityAtUtc,
    DateTime ExpiresAtUtc,
    bool IsCurrent);
