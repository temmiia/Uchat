using System.Text.Json;
using UChat.Application.Abstractions;
using UChat.Domain.Entities;

namespace UChat.Application.Users;

public sealed class UserProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IUserRepository _userRepository;

    public UserProfileService(IUserRepository userRepository)
    {
        _userRepository = userRepository;
    }

    public async Task<UserProfileResponse?> GetProfileByAccountIdAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        var user = await _userRepository.GetByAccountIdAsync(accountId, cancellationToken);
        return user is null ? null : MapToResponse(user);
    }

    public async Task<UserProfileResponse?> GetProfileByUsernameAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var cleanUsername = username.Trim().TrimStart('@').ToUpperInvariant();
        var user = await _userRepository.GetByUsernameAsync(cleanUsername, cancellationToken);
        return user is null ? null : MapToResponse(user);
    }

    public async Task<UserProfileResponse> UpdateProfileAsync(
        string accountId,
        UpdateProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new ArgumentException("AccountId cannot be null or empty.", nameof(accountId));
        }

        var user = await _userRepository.GetByAccountIdAsync(accountId, cancellationToken)
            ?? throw new KeyNotFoundException("User not found.");

        if (request.DisplayName is not null)
        {
            var trimmedName = request.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(trimmedName) || trimmedName.Length > 64)
            {
                throw new ArgumentException("Display name must be between 1 and 64 characters.");
            }

            user.DisplayName = trimmedName;
        }

        if (request.Bio is not null)
        {
            var trimmedBio = request.Bio.Trim();
            if (trimmedBio.Length > 256)
            {
                throw new ArgumentException("Bio cannot exceed 256 characters.");
            }

            user.Bio = string.IsNullOrWhiteSpace(trimmedBio) ? null : trimmedBio;
        }

        if (request.AvatarUrl is not null)
        {
            var trimmedUrl = request.AvatarUrl.Trim();
            if (trimmedUrl.Length > 512)
            {
                throw new ArgumentException("Avatar URL cannot exceed 512 characters.");
            }

            user.AvatarUrl = string.IsNullOrWhiteSpace(trimmedUrl) ? null : trimmedUrl;
        }

        if (request.StatusMessage is not null)
        {
            var trimmedStatus = request.StatusMessage.Trim();
            if (trimmedStatus.Length > 128)
            {
                throw new ArgumentException("Status message cannot exceed 128 characters.");
            }

            user.StatusMessage = string.IsNullOrWhiteSpace(trimmedStatus) ? null : trimmedStatus;
        }

        if (request.Theme is not null)
        {
            var trimmedTheme = request.Theme.Trim();
            if (trimmedTheme.Length > 64)
            {
                throw new ArgumentException("Theme name cannot exceed 64 characters.");
            }

            user.Theme = string.IsNullOrWhiteSpace(trimmedTheme) ? null : trimmedTheme;
        }

        if (request.MascotColor is not null)
        {
            var trimmedColor = request.MascotColor.Trim();
            if (trimmedColor.Length > 32)
            {
                throw new ArgumentException("Mascot color cannot exceed 32 characters.");
            }

            user.MascotColor = string.IsNullOrWhiteSpace(trimmedColor) ? null : trimmedColor;
        }

        if (request.MascotHat is not null)
        {
            var trimmedHat = request.MascotHat.Trim();
            if (trimmedHat.Length > 32)
            {
                throw new ArgumentException("Mascot hat cannot exceed 32 characters.");
            }

            user.MascotHat = string.IsNullOrWhiteSpace(trimmedHat) ? null : trimmedHat;
        }

        if (request.AccentColor is not null)
        {
            var trimmedAccent = request.AccentColor.Trim();
            if (trimmedAccent.Length > 32)
            {
                throw new ArgumentException("Accent color cannot exceed 32 characters.");
            }

            user.AccentColor = string.IsNullOrWhiteSpace(trimmedAccent) ? null : trimmedAccent;
        }

        if (request.CustomPreferences is not null)
        {
            var json = JsonSerializer.Serialize(request.CustomPreferences, JsonOptions);
            if (json.Length > 4096)
            {
                throw new ArgumentException("Custom preferences payload is too large (max 4096 characters).");
            }

            user.CustomPreferences = json;
        }

        user.UpdatedAtUtc = DateTime.UtcNow;

        await _userRepository.UpdateAsync(user, cancellationToken);

        return MapToResponse(user);
    }

    public async Task<UserProfileResponse> UpdateAvatarUrlAsync(
        string accountId,
        string avatarUrl,
        CancellationToken cancellationToken = default)
    {
        return await UpdateProfileAsync(
            accountId,
            new UpdateProfileRequest(AvatarUrl: avatarUrl),
            cancellationToken);
    }

    private static UserProfileResponse MapToResponse(User user)
    {
        Dictionary<string, string?>? preferences = null;
        if (!string.IsNullOrWhiteSpace(user.CustomPreferences))
        {
            try
            {
                preferences = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                    user.CustomPreferences,
                    JsonOptions);
            }
            catch (JsonException)
            {
                // Silently fallback to null if corrupt
            }
        }

        return new UserProfileResponse(
            AccountId: user.AccountId,
            Username: user.UserName,
            DisplayName: user.DisplayName,
            AvatarUrl: user.AvatarUrl,
            Bio: user.Bio,
            CreatedAtUtc: user.CreatedAtUtc,
            UpdatedAtUtc: user.UpdatedAtUtc,
            StatusMessage: user.StatusMessage,
            Theme: user.Theme,
            MascotColor: user.MascotColor,
            MascotHat: user.MascotHat,
            AccentColor: user.AccentColor,
            CustomPreferences: preferences,
            LastSeenAtUtc: user.LastSeenAtUtc);
    }
}
