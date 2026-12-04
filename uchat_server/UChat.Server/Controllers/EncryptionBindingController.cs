using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UChat.Crypto.Protocol;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/e2ee/binding")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public sealed class EncryptionBindingController(
    AppDbContext db,
    IWebHostEnvironment environment)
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

    private bool IsEnabled =>
        environment.IsDevelopment() ||
        environment.IsEnvironment("Testing");

    private Task<bool> IsSessionActiveAsync(
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        return db.AccountSessions.AnyAsync(x =>
            x.SessionId == SessionId &&
            x.AccountId == AccountId &&
            x.RevokedAtUtc == null &&
            x.ExpiresAtUtc > now, ct);
    }

    [HttpPost("challenge/{deviceId:guid}")]
    public async Task<IActionResult> Challenge(
        Guid deviceId,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (SessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(AccountId))
            return Unauthorized();

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        if (!await IsSessionActiveAsync(ct))
            return Unauthorized();

        var deviceExists =
            await db.EncryptionDevices.AnyAsync(x =>
                x.DeviceId == deviceId &&
                x.AccountId == AccountId &&
                x.RevokedAtUtc == null &&
                x.ProtocolVersion == 1, ct);

        if (!deviceExists)
            return NotFound();

        var binding =
            await db.EncryptionSessionBindings
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.SessionId == SessionId, ct);

        if (binding is not null &&
            binding.DeviceId != deviceId)
            return Conflict();

        await db.EncryptionBindingChallenges
            .Where(x => x.SessionId == SessionId ||
                        x.ExpiresAtUtc <= DateTime.UtcNow)
            .ExecuteDeleteAsync(ct);

        var challenge = new EncryptionBindingChallenge
        {
            ChallengeId = Guid.NewGuid(),
            SessionId = SessionId,
            DeviceId = deviceId,
            Nonce = Convert.ToBase64String(
                RandomNumberGenerator.GetBytes(32)),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        };

        db.EncryptionBindingChallenges.Add(challenge);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(MapChallenge(challenge));
    }

    [HttpPost("confirm")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> Confirm(
        DeviceBindingRequest request,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (SessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(AccountId))
            return Unauthorized();

        if (request.ChallengeId == Guid.Empty ||
            !EncryptionKeyValidator.IsCanonicalBase64(
                request.Signature, 64))
            return BadRequest();

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        if (!await IsSessionActiveAsync(ct))
            return Unauthorized();

        var now = DateTime.UtcNow;

        var challenge =
            await db.EncryptionBindingChallenges
                .AsNoTracking()
                .SingleOrDefaultAsync(x =>
                    x.ChallengeId == request.ChallengeId &&
                    x.SessionId == SessionId &&
                    x.ExpiresAtUtc > now, ct);

        if (challenge is null)
            return BadRequest();

        var device = await db.EncryptionDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.DeviceId == challenge.DeviceId &&
                x.AccountId == AccountId &&
                x.RevokedAtUtc == null &&
                x.ProtocolVersion == 1, ct);

        if (device is null)
            return NotFound();

        var payload = DeviceBindingPayload.Create(
            MapChallenge(challenge));

        if (!EncryptionKeyValidator.VerifySignature(
                device.IdentityPublicKey,
                payload,
                request.Signature))
            return BadRequest();

        var existing =
            await db.EncryptionSessionBindings
                .SingleOrDefaultAsync(
                    x => x.SessionId == SessionId, ct);

        if (existing is not null &&
            existing.DeviceId != device.DeviceId)
            return Conflict();

        var consumed =
            await db.EncryptionBindingChallenges
                .Where(x =>
                    x.ChallengeId == challenge.ChallengeId &&
                    x.SessionId == SessionId &&
                    x.ExpiresAtUtc > DateTime.UtcNow)
                .ExecuteDeleteAsync(ct);

        if (consumed != 1)
            return Conflict();

        if (existing is null)
        {
            db.EncryptionSessionBindings.Add(
                new EncryptionSessionBinding
                {
                    SessionId = SessionId,
                    DeviceId = device.DeviceId,
                    CreatedAtUtc = now
                });

            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        return NoContent();
    }

    private DeviceBindingChallenge MapChallenge(
        EncryptionBindingChallenge challenge) =>
        new(
            challenge.ChallengeId,
            challenge.SessionId,
            challenge.DeviceId,
            AccountId,
            challenge.Nonce,
            challenge.ExpiresAtUtc);
}
