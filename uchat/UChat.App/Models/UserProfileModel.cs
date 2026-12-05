using System;
using System.Collections.Generic;

namespace UChat.App.Models;

public sealed record UserProfileModel(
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
    bool HasBlockedMe = false
);

public sealed record UpdateProfileRequestModel(
    string? DisplayName = null,
    string? Bio = null,
    string? AvatarUrl = null,
    string? StatusMessage = null,
    string? Theme = null,
    string? MascotColor = null,
    string? MascotHat = null,
    string? AccentColor = null,
    Dictionary<string, string?>? CustomPreferences = null
);

public sealed record BlockedUserModel(
    string AccountId,
    string Username,
    string DisplayName,
    string? AvatarUrl,
    DateTime BlockedAtUtc
);
