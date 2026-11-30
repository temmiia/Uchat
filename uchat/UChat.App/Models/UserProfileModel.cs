using System;

namespace UChat.App.Models;

public sealed record UserProfileModel(
    string AccountId,
    string Username,
    string DisplayName,
    string? AvatarUrl,
    string? Bio,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc = null
);
