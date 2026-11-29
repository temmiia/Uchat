namespace UChat.Application.Users;

public sealed record UpdateProfileRequest(
    string? DisplayName = null,
    string? Bio = null,
    string? AvatarUrl = null);
