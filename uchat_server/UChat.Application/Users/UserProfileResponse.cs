namespace UChat.Application.Users;

public sealed record UserProfileResponse(
    string AccountId,
    string Username,
    string DisplayName,
    string? AvatarUrl,
    string? Bio,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc = null);
