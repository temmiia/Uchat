using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/auth")]
public sealed class SecurityController(
    AppDbContext db,
    IPasswordHasher<User> hasher,
    TwoFactorService twoFactor,
    AccountSessionService sessions,
    SessionConnectionRegistry connections)
    : ControllerBase
{
    private string AccountId =>
        User.FindFirstValue(
            JwtRegisteredClaimNames.Sub) ?? "";

    private Guid SessionId =>
        Guid.TryParse(
            User.FindFirstValue("sid"), out var id)
            ? id
            : Guid.Empty;

    public sealed record PasswordRequest(
        string Password);

    public sealed record FactorRequest(
        string Password,
        string Code);

    public sealed record ChangePasswordRequest(
        string CurrentPassword,
        string NewPassword,
        string? TwoFactorCode = null);

    private async Task<User?> VerifyPasswordAsync(
        string password,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(password))
            return null;

        var user = await db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.AccountId == AccountId, ct);

        if (user is null)
            return null;

        var result = hasher.VerifyHashedPassword(
            user, user.PasswordHash, password);

        return result == PasswordVerificationResult.Failed
            ? null
            : user;
    }

    [HttpGet("2fa/status")]
    public async Task<IActionResult> Status(
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var enabled = await twoFactor.IsEnabledAsync(
            AccountId, ct);

        var remaining = await db.RecoveryCodes
            .CountAsync(x =>
                x.AccountId == AccountId &&
                x.UsedAtUtc == null, ct);

        return Ok(new
        {
            enabled,
            remainingRecoveryCodes = remaining
        });
    }

    [HttpPost("2fa/setup")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Setup(
        PasswordRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var user = await VerifyPasswordAsync(
            request.Password, ct);

        if (user is null)
            return Unauthorized();

        var setup = await twoFactor.SetupAsync(
            AccountId, user.UserName, ct);

        if (setup is null)
            return Conflict(new
            {
                error = "Two-factor authentication is enabled."
            });

        return Ok(new
        {
            secret = setup.Value.Secret,
            otpauthUri = setup.Value.Uri
        });
    }

    [HttpPost("2fa/confirm")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Confirm(
        FactorRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        if (await VerifyPasswordAsync(
                request.Password, ct) is null)
        {
            return Unauthorized();
        }

        var codes = await twoFactor.ConfirmAsync(
            AccountId, request.Code, ct);

        if (codes is null)
            return BadRequest(new
            {
                error = "Invalid code or expired setup."
            });

        await sessions.RevokeOthersAsync(
            AccountId, SessionId, ct);

        return Ok(new
        {
            enabled = true,
            recoveryCodes = codes
        });
    }

    [HttpPost("2fa/recovery-codes")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> RegenerateCodes(
        FactorRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        if (await VerifyPasswordAsync(
                request.Password, ct) is null ||
            !await twoFactor.VerifyAsync(
                AccountId, request.Code, ct))
        {
            return Unauthorized();
        }

        var codes =
            await twoFactor.ReplaceRecoveryCodesAsync(
                AccountId, ct);

        await transaction.CommitAsync(ct);

        return Ok(new
        {
            recoveryCodes = codes
        });
    }

    [HttpPost("2fa/disable")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Disable(
        FactorRequest request,
        CancellationToken ct)
    {
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        if (await VerifyPasswordAsync(
                request.Password, ct) is null ||
            !await twoFactor.VerifyAsync(
                AccountId, request.Code, ct))
        {
            return Unauthorized();
        }

        await db.RecoveryCodes
            .Where(x => x.AccountId == AccountId)
            .ExecuteDeleteAsync(ct);

        await transaction.CommitAsync(ct);

        return NoContent();
    }

    [HttpPost("change-password")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(
                request.NewPassword) ||
            request.NewPassword.Length < 12 ||
            request.NewPassword.Length > 256)
        {
            return BadRequest(new
            {
                error =
                    "Password must contain 12–256 characters."
            });
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var user = await VerifyPasswordAsync(
            request.CurrentPassword, ct);

        if (user is null)
            return Unauthorized();

        if (await twoFactor.IsEnabledAsync(
                AccountId, ct) &&
            !await twoFactor.VerifyAsync(
                AccountId, request.TwoFactorCode, ct))
        {
            return Unauthorized(new
            {
                error = "Invalid authentication code."
            });
        }

        var hash = hasher.HashPassword(
            user, request.NewPassword);

        await db.Users
            .Where(x => x.AccountId == AccountId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.PasswordHash, hash),
                ct);

        var now = DateTime.UtcNow;

        await db.AccountSessions
            .Where(x =>
                x.AccountId == AccountId &&
                x.SessionId != SessionId &&
                x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.RevokedAtUtc,
                    (DateTime?)now), ct);

        await transaction.CommitAsync(ct);

        connections.DisconnectOthers(
            AccountId, SessionId);

        return NoContent();
    }
}
