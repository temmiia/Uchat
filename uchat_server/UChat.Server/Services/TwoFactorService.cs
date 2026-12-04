using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;

namespace UChat.Server.Services;

public sealed class TwoFactorService
{
    private readonly AppDbContext _db;
    private readonly IDataProtector _protector;

    public TwoFactorService(
        AppDbContext db,
        IDataProtectionProvider protection)
    {
        _db = db;

        _protector = protection.CreateProtector(
            "UChat.TwoFactor.Secret.v1");
    }

    public Task<bool> IsEnabledAsync(
        string accountId,
        CancellationToken ct = default)
    {
        return _db.AccountSecurity
            .AsNoTracking()
            .AnyAsync(x =>
                x.AccountId == accountId &&
                x.TwoFactorEnabled,
                ct);
    }

    public async Task<(string Secret, string Uri)?> SetupAsync(
        string accountId,
        string username,
        CancellationToken ct = default)
    {
        var settings = await _db.AccountSecurity
            .SingleOrDefaultAsync(
                x => x.AccountId == accountId, ct);

        if (settings?.TwoFactorEnabled == true)
            return null;

        if (settings is null)
        {
            settings = new AccountSecurity
            {
                AccountId = accountId
            };

            _db.AccountSecurity.Add(settings);
        }

        var secret = Base32Encoding.ToString(
            RandomNumberGenerator.GetBytes(20));

        settings.PendingSecret =
            _protector.Protect(secret);

        settings.PendingExpiresAtUtc =
            DateTime.UtcNow.AddMinutes(10);

        await _db.SaveChangesAsync(ct);

        var label = Uri.EscapeDataString(
            $"UChat:{username}");

        var uri =
            $"otpauth://totp/{label}" +
            $"?secret={secret}" +
            "&issuer=UChat" +
            "&algorithm=SHA1" +
            "&digits=6&period=30";

        return (secret, uri);
    }

    public async Task<string[]?> ConfirmAsync(
        string accountId,
        string code,
        CancellationToken ct = default)
    {
        await using var transaction =
            await _db.Database.BeginTransactionAsync(ct);

        var settings = await _db.AccountSecurity
            .SingleOrDefaultAsync(
                x => x.AccountId == accountId, ct);

        if (settings is null ||
            settings.TwoFactorEnabled ||
            settings.PendingSecret is null ||
            settings.PendingExpiresAtUtc is null ||
            settings.PendingExpiresAtUtc <= DateTime.UtcNow)
        {
            return null;
        }

        if (!TryVerifyTotp(
                settings.PendingSecret,
                code,
                out var step))
        {
            return null;
        }

        settings.ProtectedSecret = settings.PendingSecret;
        settings.PendingSecret = null;
        settings.PendingExpiresAtUtc = null;
        settings.TwoFactorEnabled = true;
        settings.LastUsedTimeStep = step;

        var hasRecoveryCodes = await _db.RecoveryCodes
    .AnyAsync(x => x.AccountId == accountId, ct);

        var codes = hasRecoveryCodes
            ? Array.Empty<string>()
            : await ReplaceRecoveryCodesAsync(accountId, ct);

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return codes;
    }

    public async Task<bool> VerifyAsync(
        string accountId,
        string? code,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
            return false;

        var settings = await _db.AccountSecurity
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.AccountId == accountId, ct);

        if (settings is null ||
            !settings.TwoFactorEnabled ||
            settings.ProtectedSecret is null)
        {
            return false;
        }

        code = code.Trim();

        if (code.Length == 6)
        {
            if (!TryVerifyTotp(
                    settings.ProtectedSecret,
                    code,
                    out var step))
            {
                return false;
            }

            var affected = await _db.AccountSecurity
                .Where(x =>
                    x.AccountId == accountId &&
                    x.TwoFactorEnabled &&
                    x.ProtectedSecret ==
                        settings.ProtectedSecret &&
                    x.LastUsedTimeStep < step)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(
                        x => x.LastUsedTimeStep,
                        step), ct);

            return affected == 1;
        }

        var normalized = code
            .Replace("-", "")
            .ToUpperInvariant();

        if (normalized.Length != 32 ||
            !normalized.All(Uri.IsHexDigit))
        {
            return false;
        }

        var hash = HashCode(normalized);
        var now = DateTime.UtcNow;

        var used = await _db.RecoveryCodes
            .Where(x =>
                x.AccountId == accountId &&
                x.CodeHash == hash &&
                x.UsedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.UsedAtUtc,
                    (DateTime?)now), ct);

        return used == 1;
    }

    public async Task<string[]> ReplaceRecoveryCodesAsync(
        string accountId,
        CancellationToken ct = default)
    {
        await _db.RecoveryCodes
            .Where(x => x.AccountId == accountId)
            .ExecuteDeleteAsync(ct);

        var result = new string[24];

        for (var i = 0; i < result.Length; i++)
        {
            var raw = Convert.ToHexString(
                RandomNumberGenerator.GetBytes(16));

            result[i] = string.Join("-",
                Enumerable.Range(0, 8)
                    .Select(n => raw.Substring(n * 4, 4)));

            _db.RecoveryCodes.Add(new RecoveryCode
            {
                AccountId = accountId,
                CodeHash = HashCode(raw)
            });
        }

        await _db.SaveChangesAsync(ct);

        return result;
    }

    private bool TryVerifyTotp(
        string protectedSecret,
        string code,
        out long step)
    {
        step = -1;

        if (code.Length != 6 ||
            !code.All(c => c >= '0' && c <= '9'))
        {
            return false;
        }

        var secret = _protector.Unprotect(
            protectedSecret);

        var totp = new Totp(
            Base32Encoding.ToBytes(secret));

        return totp.VerifyTotp(
            code,
            out step,
            new VerificationWindow(
                previous: 1,
                future: 1));
    }

    private static string HashCode(string code)
    {
        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(code)));
    }
}
