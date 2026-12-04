using Microsoft.EntityFrameworkCore;
using UChat.Crypto.Protocol;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;

namespace UChat.Server.Services;

public sealed class EncryptionDeviceService(
    AppDbContext db)
{
    public async Task<PreKeyBundleResponse?> ClaimBundleAsync(
        string accountId,
        Guid deviceId,
        CancellationToken ct = default)
    {
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = DateTime.UtcNow;

        var device = await db.EncryptionDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.AccountId == accountId &&
                x.DeviceId == deviceId &&
                x.RevokedAtUtc == null &&
                x.ProtocolVersion ==
                    KeySignaturePayload.ProtocolVersion,
                ct);

        if (device is null)
            return null;

        var signedKey = await db.EncryptionPreKeys
            .AsNoTracking()
            .Where(x =>
                x.DeviceId == deviceId &&
                !x.IsOneTime &&
                x.ConsumedAtUtc == null &&
                x.ExpiresAtUtc > now)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenBy(x => x.KeyId)
            .FirstOrDefaultAsync(ct);

        if (signedKey is null)
            return null;

        var oneTimeKey = await db.EncryptionPreKeys
            .AsNoTracking()
            .Where(x =>
                x.DeviceId == deviceId &&
                x.IsOneTime &&
                x.ConsumedAtUtc == null &&
                x.ExpiresAtUtc > now)
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.KeyId)
            .FirstOrDefaultAsync(ct);

        if (oneTimeKey is not null)
        {
            var consumed = await db.EncryptionPreKeys
                .Where(x =>
                    x.DeviceId == deviceId &&
                    x.KeyId == oneTimeKey.KeyId &&
                    x.IsOneTime &&
                    x.ConsumedAtUtc == null &&
                    x.ExpiresAtUtc > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(
                        x => x.ConsumedAtUtc,
                        (DateTime?)now), ct);

            if (consumed != 1)
            {
                throw new DbUpdateConcurrencyException(
                    "PreKey was already consumed.");
            }
        }

        await transaction.CommitAsync(ct);

        return new PreKeyBundleResponse(
            MapDevice(device),
            MapPreKey(signedKey),
            oneTimeKey is null
                ? null
                : MapPreKey(oneTimeKey));
    }

    public async Task<PreKeyStatusResponse> GetStatusAsync(
        string accountId,
        Guid deviceId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var keys = db.EncryptionPreKeys
            .AsNoTracking()
            .Where(x =>
                x.DeviceId == deviceId &&
                x.Device.AccountId == accountId &&
                x.Device.RevokedAtUtc == null &&
                x.ConsumedAtUtc == null &&
                x.ExpiresAtUtc > now);

        var signed = await keys.CountAsync(
            x => !x.IsOneTime, ct);

        var oneTime = await keys.CountAsync(
            x => x.IsOneTime, ct);

        return new PreKeyStatusResponse(
            signed, oneTime);
    }

    public static EncryptionDeviceResponse MapDevice(
        EncryptionDevice device)
    {
        return new EncryptionDeviceResponse(
            device.AccountId,
            device.DeviceId,
            device.DeviceName,
            device.IdentityPublicKey,
            device.AgreementPublicKey,
            device.AgreementSignature,
            device.ProtocolVersion,
            device.CreatedAtUtc);
    }

    private static PreKeyResponse MapPreKey(
        EncryptionPreKey key)
    {
        return new PreKeyResponse(
            key.KeyId,
            key.PublicKey,
            key.Signature,
            key.IsOneTime,
            key.ExpiresAtUtc);
    }
}
