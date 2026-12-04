using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
[Route("api/e2ee")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public sealed class EncryptionController(
    AppDbContext db,
    EncryptionDeviceService devices,
    IWebHostEnvironment environment)
    : ControllerBase
{
    private const int MaxDevices = 10;
    private const int MaxPreKeysPerRequest = 100;
    private const int MaxActivePreKeys = 200;

    private string AccountId =>
        User.FindFirstValue(
            JwtRegisteredClaimNames.Sub) ?? "";

    private bool IsEnabled =>
        environment.IsDevelopment() ||
        environment.IsEnvironment("Testing") ||
        HttpContext.RequestServices
            .GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()
            .GetValue<bool>("E2ee:Enabled");

    [HttpPost("devices")]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> RegisterDevice(
        RegisterEncryptionDeviceRequest request,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (string.IsNullOrWhiteSpace(AccountId))
            return Unauthorized();

        if (request.DeviceId == Guid.Empty ||
            request.ProtocolVersion !=
                KeySignaturePayload.ProtocolVersion ||
            string.IsNullOrWhiteSpace(request.DeviceName) ||
            request.DeviceName.Length > 128)
        {
            return BadRequest(new
            {
                error = "Invalid device registration."
            });
        }

        if (!EncryptionKeyValidator.IsCanonicalBase64(
                request.IdentityPublicKey, 32) ||
            !EncryptionKeyValidator.IsCanonicalBase64(
                request.AgreementPublicKey, 32))
        {
            return BadRequest(new
            {
                error = "Invalid public keys."
            });
        }

        var payload =
            KeySignaturePayload.ForDeviceAgreement(
                AccountId,
                request.DeviceId,
                Convert.FromBase64String(
                    request.IdentityPublicKey),
                Convert.FromBase64String(
                    request.AgreementPublicKey));

        if (!EncryptionKeyValidator.VerifySignature(
                request.IdentityPublicKey,
                payload,
                request.AgreementSignature))
        {
            return BadRequest(new
            {
                error = "Invalid device signature."
            });
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var existing = await db.EncryptionDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.DeviceId == request.DeviceId, ct);

        if (existing is not null)
        {
            if (existing.AccountId != AccountId ||
                existing.RevokedAtUtc is not null ||
                existing.IdentityPublicKey !=
                    request.IdentityPublicKey ||
                existing.AgreementPublicKey !=
                    request.AgreementPublicKey ||
                existing.AgreementSignature !=
                    request.AgreementSignature ||
                existing.ProtocolVersion !=
                    request.ProtocolVersion)
            {
                return Conflict(new
                {
                    error = "Device registration conflict."
                });
            }

            return Ok(
                EncryptionDeviceService.MapDevice(existing));
        }

        var count = await db.EncryptionDevices.CountAsync(
            x => x.AccountId == AccountId &&
                 x.RevokedAtUtc == null, ct);

        if (count >= MaxDevices)
        {
            return Conflict(new
            {
                error = "Device limit reached."
            });
        }

        var device = new EncryptionDevice
        {
            AccountId = AccountId,
            DeviceId = request.DeviceId,
            DeviceName = request.DeviceName.Trim(),
            IdentityPublicKey = request.IdentityPublicKey,
            AgreementPublicKey = request.AgreementPublicKey,
            AgreementSignature = request.AgreementSignature,
            ProtocolVersion = request.ProtocolVersion,
            CreatedAtUtc = DateTime.UtcNow
        };

        db.EncryptionDevices.Add(device);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return StatusCode(
            StatusCodes.Status201Created,
            EncryptionDeviceService.MapDevice(device));
    }

    [HttpGet("devices/{accountId}")]
    public async Task<IActionResult> GetDevices(
        string accountId,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (!await CanAccessAccountAsync(accountId, ct))
            return Forbid();

        var result = await db.EncryptionDevices
            .AsNoTracking()
            .Where(x =>
                x.AccountId == accountId &&
                x.RevokedAtUtc == null)
            .OrderBy(x => x.CreatedAtUtc)
            .ToListAsync(ct);

        return Ok(result.Select(
            EncryptionDeviceService.MapDevice).ToArray());
    }

    [HttpDelete("devices/{deviceId:guid}")]
    public async Task<IActionResult> RevokeDevice(
        Guid deviceId,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        var now = DateTime.UtcNow;

        var updated = await db.EncryptionDevices
            .Where(x =>
                x.AccountId == AccountId &&
                x.DeviceId == deviceId &&
                x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.RevokedAtUtc,
                    (DateTime?)now), ct);

        return updated == 1
            ? NoContent()
            : NotFound();
    }

    [HttpPost("devices/{deviceId:guid}/prekeys")]
    [RequestSizeLimit(131072)]
    public async Task<IActionResult> PublishPreKeys(
        Guid deviceId,
        PublishPreKeysRequest request,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (request.Keys is null ||
            request.Keys.Length is < 1 or > MaxPreKeysPerRequest)
        {
            return BadRequest(new
            {
                error = "Invalid PreKey batch size."
            });
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var device = await db.EncryptionDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.AccountId == AccountId &&
                x.DeviceId == deviceId &&
                x.RevokedAtUtc == null, ct);

        if (device is null)
            return NotFound();

        var now = DateTime.UtcNow;
        var seen = new HashSet<Guid>();

        var pending = new List<EncryptionPreKey>();

        foreach (var key in request.Keys)
        {
            if (key is null ||
                key.KeyId == Guid.Empty ||
                !seen.Add(key.KeyId) ||
                key.ExpiresAtUtc.Kind != DateTimeKind.Utc ||
                key.ExpiresAtUtc <= now ||
                key.ExpiresAtUtc > now.AddDays(30) ||
                !EncryptionKeyValidator.IsCanonicalBase64(
                    key.PublicKey, 32))
            {
                return BadRequest(new
                {
                    error = "Invalid PreKey."
                });
            }

            var payload = KeySignaturePayload.ForPreKey(
                AccountId,
                deviceId,
                key.KeyId,
                Convert.FromBase64String(key.PublicKey),
                key.IsOneTime,
                key.ExpiresAtUtc);

            if (!EncryptionKeyValidator.VerifySignature(
                    device.IdentityPublicKey,
                    payload,
                    key.Signature))
            {
                return BadRequest(new
                {
                    error = "Invalid PreKey signature."
                });
            }

            var existing = await db.EncryptionPreKeys
                .AsNoTracking()
                .SingleOrDefaultAsync(x =>
                    x.DeviceId == deviceId &&
                    x.KeyId == key.KeyId, ct);

            if (existing is not null)
            {
                if (existing.PublicKey != key.PublicKey ||
                    existing.Signature != key.Signature ||
                    existing.IsOneTime != key.IsOneTime ||
                    existing.ExpiresAtUtc != key.ExpiresAtUtc)
                {
                    return Conflict(new
                    {
                        error = "PreKey ID already exists."
                    });
                }

                // Never reset ConsumedAtUtc.
                continue;
            }

            var publicKeyExists =
                await db.EncryptionPreKeys.AnyAsync(x =>
                    x.DeviceId == deviceId &&
                    x.PublicKey == key.PublicKey, ct);

            if (publicKeyExists ||
                pending.Any(x =>
                    x.PublicKey == key.PublicKey) ||
                key.PublicKey == device.AgreementPublicKey)
            {
                return Conflict(new
                {
                    error = "PreKey material already exists."
                });
            }

            pending.Add(new EncryptionPreKey
            {
                DeviceId = deviceId,
                KeyId = key.KeyId,
                PublicKey = key.PublicKey,
                Signature = key.Signature,
                IsOneTime = key.IsOneTime,
                CreatedAtUtc = now,
                ExpiresAtUtc = key.ExpiresAtUtc
            });
        }

        var activeCount =
            await db.EncryptionPreKeys.CountAsync(x =>
                x.DeviceId == deviceId &&
                x.ConsumedAtUtc == null &&
                x.ExpiresAtUtc > now, ct);

        if (activeCount + pending.Count > MaxActivePreKeys)
        {
            return Conflict(new
            {
                error = "Active PreKey limit reached."
            });
        }

        db.EncryptionPreKeys.AddRange(pending);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(new
        {
            published = pending.Count
        });
    }

    [HttpGet("devices/{deviceId:guid}/prekeys/status")]
    public async Task<IActionResult> GetPreKeyStatus(
        Guid deviceId,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        var exists = await db.EncryptionDevices.AnyAsync(x =>
            x.DeviceId == deviceId &&
            x.AccountId == AccountId &&
            x.RevokedAtUtc == null, ct);

        if (!exists)
            return NotFound();

        return Ok(await devices.GetStatusAsync(
            AccountId, deviceId, ct));
    }

    [HttpPost("bundles/{accountId}/{deviceId:guid}")]
    public async Task<IActionResult> ClaimBundle(
        string accountId,
        Guid deviceId,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (!await CanAccessAccountAsync(accountId, ct))
            return Forbid();

        try
        {
            var bundle = await devices.ClaimBundleAsync(
                accountId, deviceId, ct);

            return bundle is null
                ? NotFound()
                : Ok(bundle);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new
            {
                error = "Concurrent PreKey claim. Retry."
            });
        }
    }

    private async Task<bool> CanAccessAccountAsync(
        string targetAccountId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(AccountId) ||
            string.IsNullOrWhiteSpace(targetAccountId))
        {
            return false;
        }

        if (AccountId == targetAccountId)
            return true;

        return await db.Members
            .AsNoTracking()
            .AnyAsync(member =>
                member.AccountId == AccountId &&
                db.Members.Any(other =>
                    other.ConversationId ==
                        member.ConversationId &&
                    other.AccountId == targetAccountId),
                ct);
    }
}
