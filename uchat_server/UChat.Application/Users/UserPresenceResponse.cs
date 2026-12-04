namespace UChat.Application.Users;

public sealed record UserPresenceResponse(
    string AccountId,
    string Username,
    bool IsOnline,
    DateTime? LastSeenAtUtc);
