using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UChat.Application.Auth;
using UChat.Application.Users;
using UChat.Server.Services;
using UChat.Infrastructure.Data;

namespace UChat.Server.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly RegisterUserService _registerService;
    private readonly LoginUserService _loginService;
    private readonly JwtTokenService _jwtTokenService;
    private readonly UserProfileService _userProfileService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        RegisterUserService registerService,
        LoginUserService loginService,
        JwtTokenService jwtTokenService,
        UserProfileService userProfileService,
        ILogger<AuthController> logger)
    {
        _registerService = registerService;
        _loginService = loginService;
        _jwtTokenService = jwtTokenService;
        _userProfileService = userProfileService;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<ActionResult<RegisterResponse>> Register(
    [FromBody] RegisterRequest request,
    [FromServices] AppDbContext db,
    [FromServices] TwoFactorService twoFactorService,
    CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        try
        {
            await using var transaction =
                await db.Database.BeginTransactionAsync(
                    cancellationToken);

            var user = await _registerService.RegisterAsync(
                request, cancellationToken);

            var recoveryCodes =
                await twoFactorService.ReplaceRecoveryCodesAsync(
                    user.AccountId,
                    cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            _logger.LogInformation(
                "New user registered: UserName={UserName}, AccountId={AccountId}",
                user.UserName,
                user.AccountId);

            var response = new RegisterResponse(
                user.AccountId,
                user.UserName,
                user.DisplayName,
                recoveryCodes);

            return StatusCode(
                StatusCodes.Status201Created,
                response);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                error = ex.Message
            });
        }
        catch (InvalidOperationException ex)
            when (ex.Message == "Username is already taken.")
        {
            return Conflict(new
            {
                error = "Username is already taken."
            });
        }
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    public async Task<ActionResult<LoginResponse>> Login(
        [FromBody] LoginRequest request,
        [FromServices] AppDbContext db,
        [FromServices] AccountSessionService sessionService,
        [FromServices] TwoFactorService twoFactorService,
        CancellationToken cancellationToken)
    {
        var user = await _loginService.LoginAsync(
            request, cancellationToken);

        if (user is null)
        {
            _logger.LogWarning(
                "Security event: Failed login attempt for username '{UserName}' from IP {RemoteIp}",
                request.Username?.Trim(),
                HttpContext.Connection.RemoteIpAddress?.ToString());

            return Unauthorized(new
            {
                error = "Invalid username or password."
            });
        }

        Response.Headers.CacheControl = "no-store";

        if (await twoFactorService.IsEnabledAsync(
                user.AccountId,
                cancellationToken))
        {
            if (string.IsNullOrWhiteSpace(
                    request.TwoFactorCode))
            {
                return Unauthorized(new
                {
                    error = "Two-factor authentication required.",
                    code = "two_factor_required"
                });
            }

            var verified = await twoFactorService.VerifyAsync(
                user.AccountId,
                request.TwoFactorCode,
                cancellationToken);

            if (!verified)
            {
                return Unauthorized(new
                {
                    error = "Invalid authentication code.",
                    code = "invalid_two_factor_code"
                });
            }
        }

        var (session, refreshToken) =
    await sessionService.CreateAsync(
        user.AccountId,
        request.DeviceName,
        HttpContext.Connection.RemoteIpAddress?.ToString(),
        Request.Headers.UserAgent.ToString(),
        cancellationToken);

        user.LastSeenAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var token = _jwtTokenService.GenerateToken(
            user,
            session.SessionId);

        Response.Headers.CacheControl = "no-store";

        _logger.LogInformation(
            "Account {AccountId} logged in. Session: {SessionId}",
            user.AccountId,
            session.SessionId);

        return Ok(new LoginResponse(
            AccessToken: token,
            TokenType: "Bearer",
            ExpiresIn: JwtTokenService.AccessTokenLifetimeSeconds,
            RefreshToken: refreshToken,
            SessionId: session.SessionId,
            RefreshTokenExpiresAtUtc: session.ExpiresAtUtc));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var accountId = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value;

        if (string.IsNullOrWhiteSpace(accountId))
        {
            _logger.LogWarning("Security event: /api/auth/me called with token missing sub/nameidentifier claim");
            return Unauthorized(new { error = "Unauthorized." });
        }

        var profile = await _userProfileService.GetProfileByAccountIdAsync(accountId, cancellationToken);
        if (profile is null)
        {
            return Ok(new
            {
                accountId,
                username = User.Identity?.Name
            });
        }

        return Ok(profile);
    }
}
