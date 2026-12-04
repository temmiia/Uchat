using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UChat.Application.Auth;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/auth")]
public sealed class SessionsController : ControllerBase
{
    private readonly AccountSessionService _sessions;
    private readonly JwtTokenService _jwt;

    public SessionsController(
        AccountSessionService sessions,
        JwtTokenService jwt)
    {
        _sessions = sessions;
        _jwt = jwt;
    }

    private string? AccountId =>
        User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

    private Guid CurrentSessionId =>
        Guid.TryParse(User.FindFirstValue("sid"), out var id)
            ? id
            : Guid.Empty;

    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [HttpPost("refresh")]
    public async Task<ActionResult<LoginResponse>> Refresh(
        [FromBody] RefreshTokenRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var result = await _sessions.RotateAsync(
            request.SessionId,
            request.RefreshToken,
            ct);

        if (result is null)
        {
            return Unauthorized(new
            {
                error = "Invalid or expired refresh token."
            });
        }

        var (session, refreshToken) = result.Value;

        return Ok(new LoginResponse(
            AccessToken: _jwt.GenerateToken(
                session.User,
                session.SessionId),
            TokenType: "Bearer",
            ExpiresIn: JwtTokenService.AccessTokenLifetimeSeconds,
            RefreshToken: refreshToken,
            SessionId: session.SessionId,
            RefreshTokenExpiresAtUtc: session.ExpiresAtUtc));
    }

    [HttpGet("sessions")]
    public async Task<ActionResult<
        IReadOnlyList<AccountSessionResponse>>> GetSessions(
        CancellationToken ct)
    {
        var accountId = AccountId;
        var sessionId = CurrentSessionId;

        if (string.IsNullOrWhiteSpace(accountId) ||
            sessionId == Guid.Empty)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";

        return Ok(await _sessions.GetActiveSessionsAsync(
            accountId,
            sessionId,
            ct));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(
        CancellationToken ct)
    {
        var accountId = AccountId;
        var sessionId = CurrentSessionId;

        if (string.IsNullOrWhiteSpace(accountId) ||
            sessionId == Guid.Empty)
        {
            return Unauthorized();
        }

        await _sessions.RevokeAsync(
            accountId,
            sessionId,
            ct);

        return NoContent();
    }

    [HttpDelete("sessions/{sessionId:guid}")]
    public async Task<IActionResult> RevokeSession(
        Guid sessionId,
        CancellationToken ct)
    {
        var accountId = AccountId;

        if (string.IsNullOrWhiteSpace(accountId) ||
            CurrentSessionId == Guid.Empty)
        {
            return Unauthorized();
        }

        var revoked = await _sessions.RevokeAsync(
            accountId,
            sessionId,
            ct);

        return revoked ? NoContent() : NotFound();
    }

    [HttpPost("sessions/revoke-others")]
    public async Task<IActionResult> RevokeOthers(
        CancellationToken ct)
    {
        var accountId = AccountId;
        var sessionId = CurrentSessionId;

        if (string.IsNullOrWhiteSpace(accountId) ||
            sessionId == Guid.Empty)
        {
            return Unauthorized();
        }

        var revokedCount = await _sessions.RevokeOthersAsync(
            accountId,
            sessionId,
            ct);

        return Ok(new { revokedCount });
    }
}
