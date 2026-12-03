namespace UChat.Application.Users;

public sealed record UpdateProfileRequest(
    string? DisplayName = null,
    string? Bio = null,
    string? AvatarUrl = null,
    string? StatusMessage = null,
    string? Theme = null,
    string? MascotColor = null,
    string? MascotHat = null,
    string? AccentColor = null,
    Dictionary<string, string?>? CustomPreferences = null);
