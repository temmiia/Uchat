namespace UChat.Application.Users;

public sealed record UserProfileResponse(
    string AccountId,
    string Username,
    string DisplayName,
    string? AvatarUrl,
    string? Bio,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc = null,
    string? StatusMessage = null,
    string? Theme = null,
    string? MascotColor = null,
    string? MascotHat = null,
    string? AccentColor = null,
    Dictionary<string, string?>? CustomPreferences = null,
    bool IsOnline = false,
    DateTime? LastSeenAtUtc = null,
    bool IsBlockedByMe = false,
    bool HasBlockedMe = false);
