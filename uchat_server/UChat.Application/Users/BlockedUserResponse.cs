namespace UChat.Application.Users;

public sealed record BlockedUserResponse(
    string AccountId,
    string Username,
    string DisplayName,
    string? AvatarUrl,
    DateTime BlockedAtUtc);
