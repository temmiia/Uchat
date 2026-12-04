using Microsoft.EntityFrameworkCore;
using UChat.Application.Auth;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;

namespace UChat.Server.Services;

public sealed class AccountSessionService
{
    private readonly AppDbContext _db;
    private readonly SessionConnectionRegistry _connections;

    public AccountSessionService(
        AppDbContext db,
        SessionConnectionRegistry connections)
    {
        _db = db;
        _connections = connections;
    }

    public async Task<(AccountSession Session, string RefreshToken)>
        CreateAsync(
            string accountId,
            string? deviceName,
            string? ipAddress,
            string? userAgent,
            CancellationToken ct = default)
    {
        var refreshToken = RefreshTokenGenerator.Generate();

        var session = new AccountSession(
            accountId,
            Normalize(deviceName, 128) ?? "Unknown device",
            RefreshTokenGenerator.Hash(refreshToken),
            DateTime.UtcNow.AddDays(30))
        {
            IpAddress = Normalize(ipAddress, 64),
            UserAgent = Normalize(userAgent, 512)
        };

        _db.AccountSessions.Add(session);
        await _db.SaveChangesAsync(ct);

        return (session, refreshToken);
    }

    public Task<bool> IsActiveAsync(
        string accountId,
        Guid sessionId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        return _db.AccountSessions
            .AsNoTracking()
            .AnyAsync(x =>
                x.SessionId == sessionId &&
                x.AccountId == accountId &&
                x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > now,
                ct);
    }

    public async Task<IReadOnlyList<AccountSessionResponse>>
        GetActiveSessionsAsync(
            string accountId,
            Guid currentSessionId,
            CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        return await _db.AccountSessions
            .AsNoTracking()
            .Where(x =>
                x.AccountId == accountId &&
                x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > now)
            .OrderByDescending(x =>
                x.SessionId == currentSessionId)
            .ThenByDescending(x =>
                x.LastActivityAtUtc)
            .Select(x => new AccountSessionResponse(
                x.SessionId,
                x.DeviceName,
                x.IpAddress,
                x.UserAgent,
                x.CreatedAtUtc,
                x.LastActivityAtUtc,
                x.ExpiresAtUtc,
                x.SessionId == currentSessionId))
            .ToListAsync(ct);
    }

    public async Task<bool> RevokeAsync(
    string accountId,
    Guid sessionId,
    CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var affected = await _db.AccountSessions
            .Where(x =>
                x.AccountId == accountId &&
                x.SessionId == sessionId &&
                x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.RevokedAtUtc,
                    (DateTime?)now),
                ct);

        _connections.DisconnectSession(
            accountId,
            sessionId);

        return affected > 0;
    }

    public async Task<int> RevokeOthersAsync(
    string accountId,
    Guid currentSessionId,
    CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var affected = await _db.AccountSessions
            .Where(x =>
                x.AccountId == accountId &&
                x.SessionId != currentSessionId &&
                x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.RevokedAtUtc,
                    (DateTime?)now),
                ct);

        _connections.DisconnectOthers(
            accountId,
            currentSessionId);

        return affected;
    }

    public async Task TouchAsync(
        string accountId,
        Guid sessionId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var threshold = now.AddMinutes(-1);

        await _db.AccountSessions
            .Where(x =>
                x.AccountId == accountId &&
                x.SessionId == sessionId &&
                x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > now &&
                x.LastActivityAtUtc < threshold)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.LastActivityAtUtc,
                    now),
                ct);
    }

    private static string? Normalize(
        string? value,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.Trim();

        return value.Length <= maxLength
            ? value
            : value[..maxLength];
    }
    public async Task<(AccountSession Session, string RefreshToken)?>
        RotateAsync(
            Guid sessionId,
            string refreshToken,
            CancellationToken ct = default)
    {
        if (sessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(refreshToken) ||
            refreshToken.Length != 64)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var oldHash = RefreshTokenGenerator.Hash(refreshToken);

        var newToken = RefreshTokenGenerator.Generate();
        var newHash = RefreshTokenGenerator.Hash(newToken);

        await using var transaction =
            await _db.Database.BeginTransactionAsync(ct);

        var affected = await _db.AccountSessions
            .Where(x =>
                x.SessionId == sessionId &&
                x.RefreshTokenHash == oldHash &&
                x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.RefreshTokenHash, newHash)
                .SetProperty(x => x.LastActivityAtUtc, now),
                ct);

        if (affected == 1)
        {
            _db.UsedRefreshTokens.Add(
                new UsedRefreshToken(sessionId, oldHash));

            await _db.SaveChangesAsync(ct);

            var session = await _db.AccountSessions
                .AsNoTracking()
                .Include(x => x.User)
                .SingleAsync(
                    x => x.SessionId == sessionId,
                    ct);

            await transaction.CommitAsync(ct);

            return (session, newToken);
        }

        // Проверяем, использовался ли этот токен ранее.
        var reused = await _db.UsedRefreshTokens
            .AsNoTracking()
            .AnyAsync(x =>
                x.SessionId == sessionId &&
                x.TokenHash == oldHash,
                ct);

        if (!reused)
        {
            await transaction.RollbackAsync(ct);
            return null;
        }

        // Повторное использование настоящего старого токена.
        var compromisedSession = await _db.AccountSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.SessionId == sessionId,
                ct);

        if (compromisedSession is null)
        {
            await transaction.RollbackAsync(ct);
            return null;
        }

        await _db.AccountSessions
            .Where(x =>
                x.SessionId == sessionId &&
                x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.RevokedAtUtc,
                    (DateTime?)now),
                ct);

        await transaction.CommitAsync(ct);

        _connections.DisconnectSession(
            compromisedSession.AccountId,
            sessionId);

        return null;
    }
}
