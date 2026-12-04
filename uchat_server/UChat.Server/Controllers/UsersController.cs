using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UChat.Application.Users;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController : ControllerBase
{
    private static readonly HashSet<string> AllowedAvatarExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp"
    };

    private readonly SearchUsersService _searchUsersService;
    private readonly UserProfileService _userProfileService;
    private readonly ChatEventPublisher _chatEventPublisher;
    private readonly UserPresenceTracker? _presenceTracker;
    private readonly UserBlockService? _blockService;
    private readonly ILogger<UsersController> _logger;

    public UsersController(
        SearchUsersService searchUsersService,
        UserProfileService userProfileService,
        ChatEventPublisher chatEventPublisher,
        ILogger<UsersController> logger,
        UserPresenceTracker? presenceTracker = null,
        UserBlockService? blockService = null)
    {
        _searchUsersService = searchUsersService;
        _userProfileService = userProfileService;
        _chatEventPublisher = chatEventPublisher;
        _logger = logger;
        _presenceTracker = presenceTracker;
        _blockService = blockService;
    }

    private string? CurrentAccountId =>
        User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? User.FindFirst("sub")?.Value;

    [HttpGet("search")]
    public async Task<ActionResult<IReadOnlyList<UserSearchResult>>> Search(
        [FromQuery] string query,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (limit is <= 0 or > 100)
        {
            limit = 20;
        }

        var results = await _searchUsersService.SearchAsync(query, limit, cancellationToken);
        if (_presenceTracker is null || results.Count == 0)
        {
            return Ok(results);
        }

        var enriched = new List<UserSearchResult>(results.Count);
        foreach (var item in results)
        {
            var isOnline = await _presenceTracker.IsUserOnlineAsync(item.UserName);
            var lastSeen = isOnline ? DateTime.UtcNow : (_presenceTracker.GetLastSeenAtUtc(item.UserName) ?? item.LastSeenAtUtc);
            enriched.Add(item with { IsOnline = isOnline, LastSeenAtUtc = lastSeen });
        }

        return Ok(enriched);
    }

    [HttpGet("blocks")]
    public async Task<ActionResult<IReadOnlyList<BlockedUserResponse>>> GetBlockedUsers(
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        if (_blockService is null)
        {
            return Ok(Array.Empty<BlockedUserResponse>());
        }

        var blocked = await _blockService.GetBlockedUsersAsync(accountId, cancellationToken);
        return Ok(blocked);
    }

    [HttpPost("{username}/block")]
    [HttpPost("blocks/{username}")]
    public async Task<ActionResult<BlockedUserResponse>> BlockUser(
        [FromRoute] string username,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        if (_blockService is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            var result = await _blockService.BlockByUsernameAsync(accountId, username, cancellationToken);
            await _chatEventPublisher.PublishUserBlockChangedAsync(
                accountId,
                result.AccountId,
                result.Username,
                true,
                cancellationToken);

            _logger.LogInformation("Account {AccountId} blocked user {TargetAccountId}", accountId, result.AccountId);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpDelete("{username}/block")]
    [HttpDelete("blocks/{username}")]
    public async Task<IActionResult> UnblockUser(
        [FromRoute] string username,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        if (_blockService is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            var (removed, targetAccountId, targetUsername) =
                await _blockService.UnblockByUsernameAsync(accountId, username, cancellationToken);

            if (removed && targetAccountId is not null && targetUsername is not null)
            {
                await _chatEventPublisher.PublishUserBlockChangedAsync(
                    accountId,
                    targetAccountId,
                    targetUsername,
                    false,
                    cancellationToken);

                _logger.LogInformation("Account {AccountId} unblocked user {TargetAccountId}", accountId, targetAccountId);
            }

            return NoContent();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpGet("{username}/presence")]
    public async Task<ActionResult<UserPresenceResponse>> GetUserPresence(
        [FromRoute] string username,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return BadRequest(new { error = "Username cannot be empty." });
        }

        var profile = await _userProfileService.GetProfileByUsernameAsync(username, cancellationToken);
        if (profile is null)
        {
            return NotFound(new { error = $"User '{username}' was not found." });
        }

        var isOnline = _presenceTracker is not null && await _presenceTracker.IsUserOnlineAsync(profile.Username);
        var lastSeen = isOnline
            ? DateTime.UtcNow
            : (_presenceTracker?.GetLastSeenAtUtc(profile.Username) ?? profile.LastSeenAtUtc);

        return Ok(new UserPresenceResponse(profile.AccountId, profile.Username, isOnline, lastSeen));
    }

    [HttpGet("profile")]
    [HttpGet("me")]
    public async Task<ActionResult<UserProfileResponse>> GetMyProfile(
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        var profile = await _userProfileService.GetProfileByAccountIdAsync(accountId, cancellationToken);
        if (profile is null)
        {
            return NotFound(new { error = "User profile not found." });
        }

        return Ok(await EnrichProfileAsync(profile, accountId, cancellationToken));
    }

    [HttpGet("{username}")]
    public async Task<ActionResult<UserProfileResponse>> GetUserProfile(
        [FromRoute] string username,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return BadRequest(new { error = "Username cannot be empty." });
        }

        var profile = await _userProfileService.GetProfileByUsernameAsync(username, cancellationToken);
        if (profile is null)
        {
            return NotFound(new { error = $"User '{username}' was not found." });
        }

        return Ok(await EnrichProfileAsync(profile, CurrentAccountId, cancellationToken));
    }

    private async Task<UserProfileResponse> EnrichProfileAsync(
        UserProfileResponse profile,
        string? viewerAccountId,
        CancellationToken cancellationToken)
    {
        var isOnline = _presenceTracker is not null && await _presenceTracker.IsUserOnlineAsync(profile.Username);
        var lastSeen = isOnline
            ? DateTime.UtcNow
            : (_presenceTracker?.GetLastSeenAtUtc(profile.Username) ?? profile.LastSeenAtUtc);

        var isBlockedByMe = false;
        var hasBlockedMe = false;
        if (_blockService is not null && !string.IsNullOrWhiteSpace(viewerAccountId))
        {
            (isBlockedByMe, hasBlockedMe) = await _blockService.GetBlockStateAsync(
                viewerAccountId,
                profile.AccountId,
                cancellationToken);
        }

        return profile with
        {
            IsOnline = isOnline,
            LastSeenAtUtc = lastSeen,
            IsBlockedByMe = isBlockedByMe,
            HasBlockedMe = hasBlockedMe
        };
    }

    [HttpPut("profile")]
    [HttpPatch("profile")]
    public async Task<ActionResult<UserProfileResponse>> UpdateProfile(
        [FromBody] UpdateProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        try
        {
            var updated = await _userProfileService.UpdateProfileAsync(accountId, request, cancellationToken);
            _logger.LogInformation("Profile updated for AccountId {AccountId}", accountId);
            await _chatEventPublisher.PublishUserProfileUpdatedAsync(updated, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpPost("avatar")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(5 * 1024 * 1024)] // 5 MB max
    public async Task<ActionResult<UserProfileResponse>> UploadAvatar(
        IFormFile? file,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = "No file or avatar URL was provided." });
        }

        if (file.Length > 5 * 1024 * 1024)
        {
            return BadRequest(new { error = "Avatar file size cannot exceed 5 MB." });
        }

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedAvatarExtensions.Contains(extension))
        {
            return BadRequest(new
            {
                error = $"Invalid file format '{extension}'. Allowed formats: {string.Join(", ", AllowedAvatarExtensions)}"
            });
        }

        var safeFileName = $"{accountId}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{extension}";
        var appDataDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var avatarDir = Path.Combine(appDataDir, "UChat", "avatars");
        Directory.CreateDirectory(avatarDir);

        var filePath = Path.Combine(avatarDir, safeFileName);
        await using (var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(stream, cancellationToken);
        }

        var avatarUrl = $"/api/users/avatars/{safeFileName}";
        var updatedProfile = await _userProfileService.UpdateAvatarUrlAsync(accountId, avatarUrl, cancellationToken);
        await _chatEventPublisher.PublishUserProfileUpdatedAsync(updatedProfile, cancellationToken);

        _logger.LogInformation("New avatar uploaded for AccountId {AccountId}: {AvatarUrl}", accountId, avatarUrl);
        return Ok(updatedProfile);
    }

    [HttpPost("avatar")]
    [Consumes("application/json")]
    public async Task<ActionResult<UserProfileResponse>> UpdateAvatarJson(
        [FromBody] UpdateProfileRequest jsonRequest,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        if (jsonRequest?.AvatarUrl is null)
        {
            return BadRequest(new { error = "No avatar URL was provided." });
        }

        try
        {
            var profile = await _userProfileService.UpdateAvatarUrlAsync(accountId, jsonRequest.AvatarUrl, cancellationToken);
            await _chatEventPublisher.PublishUserProfileUpdatedAsync(profile, cancellationToken);
            return Ok(profile);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [AllowAnonymous]
    [HttpGet("avatars/{fileName}")]
    public IActionResult GetAvatarImage([FromRoute] string fileName)
    {
        var safeFileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            return BadRequest();
        }

        var appDataDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var filePath = Path.Combine(appDataDir, "UChat", "avatars", safeFileName);

        if (!System.IO.File.Exists(filePath))
        {
            return NotFound();
        }

        var extension = Path.GetExtension(safeFileName).ToLowerInvariant();
        var contentType = extension switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };

        return PhysicalFile(filePath, contentType);
    }
}
