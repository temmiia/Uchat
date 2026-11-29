using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UChat.Application.Users;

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
    private readonly ILogger<UsersController> _logger;

    public UsersController(
        SearchUsersService searchUsersService,
        UserProfileService userProfileService,
        ILogger<UsersController> logger)
    {
        _searchUsersService = searchUsersService;
        _userProfileService = userProfileService;
        _logger = logger;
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
        return Ok(results);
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

        return Ok(profile);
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

        return Ok(profile);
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
    [RequestSizeLimit(5 * 1024 * 1024)] // 5 MB max
    public async Task<ActionResult<UserProfileResponse>> UploadAvatar(
        IFormFile? file,
        [FromBody] UpdateProfileRequest? jsonRequest,
        CancellationToken cancellationToken = default)
    {
        var accountId = CurrentAccountId;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Unauthorized();
        }

        // Support direct AvatarUrl update via JSON if no multipart file was sent
        if (file is null && jsonRequest?.AvatarUrl is not null)
        {
            try
            {
                var profile = await _userProfileService.UpdateAvatarUrlAsync(accountId, jsonRequest.AvatarUrl, cancellationToken);
                return Ok(profile);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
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

        _logger.LogInformation("New avatar uploaded for AccountId {AccountId}: {AvatarUrl}", accountId, avatarUrl);
        return Ok(updatedProfile);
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
