using Microsoft.EntityFrameworkCore;
using UChat.Application.Users;
using UChat.Domain.Entities;
using UChat.Infrastructure.Data;

namespace UChat.Server.Services;

public sealed class UserBlockService
{
    public const string BlockedErrorCode = "USER_BLOCKED";
    public const string BlockedErrorMessage = "Cannot interact with a blocked user.";

    private readonly AppDbContext _db;

    public UserBlockService(AppDbContext db)
    {
        _db = db;
    }

    public Task<bool> IsBlockedBetweenAsync(
        string accountA,
        string accountB,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountA) ||
            string.IsNullOrWhiteSpace(accountB) ||
            string.Equals(accountA, accountB, StringComparison.Ordinal))
        {
            return Task.FromResult(false);
        }

        return _db.UserBlocks
            .AsNoTracking()
            .AnyAsync(b =>
                (b.BlockerAccountId == accountA && b.BlockedAccountId == accountB) ||
                (b.BlockerAccountId == accountB && b.BlockedAccountId == accountA), ct);
    }

    public async Task<(bool IsBlockedByMe, bool HasBlockedMe)> GetBlockStateAsync(
        string meAccountId,
        string otherAccountId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(meAccountId) ||
            string.IsNullOrWhiteSpace(otherAccountId) ||
            string.Equals(meAccountId, otherAccountId, StringComparison.Ordinal))
        {
            return (false, false);
        }

        var blocks = await _db.UserBlocks
            .AsNoTracking()
            .Where(b =>
                (b.BlockerAccountId == meAccountId && b.BlockedAccountId == otherAccountId) ||
                (b.BlockerAccountId == otherAccountId && b.BlockedAccountId == meAccountId))
            .Select(b => b.BlockerAccountId)
            .ToListAsync(ct);

        return (
            blocks.Contains(meAccountId, StringComparer.Ordinal),
            blocks.Contains(otherAccountId, StringComparer.Ordinal));
    }

    public async Task<IReadOnlyList<BlockedUserResponse>> GetBlockedUsersAsync(
        string accountId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return Array.Empty<BlockedUserResponse>();
        }

        return await _db.UserBlocks
            .AsNoTracking()
            .Where(b => b.BlockerAccountId == accountId)
            .Include(b => b.Blocked)
            .OrderByDescending(b => b.CreatedAtUtc)
            .Select(b => new BlockedUserResponse(
                b.BlockedAccountId,
                b.Blocked.UserName,
                b.Blocked.DisplayName,
                b.Blocked.AvatarUrl,
                b.CreatedAtUtc))
            .ToListAsync(ct);
    }

    public async Task<BlockedUserResponse> BlockByUsernameAsync(
        string blockerAccountId,
        string targetUsername,
        CancellationToken ct = default)
    {
        var clean = targetUsername?.Trim().TrimStart('@').Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            throw new ArgumentException("Username is required.", nameof(targetUsername));
        }

        var normalized = clean.ToUpperInvariant();
        var target = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName.ToUpper() == normalized, ct)
            ?? throw new KeyNotFoundException($"User '{clean}' was not found.");

        if (string.Equals(target.AccountId, blockerAccountId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Cannot block yourself.");
        }

        var existing = await _db.UserBlocks
            .AsNoTracking()
            .FirstOrDefaultAsync(b =>
                b.BlockerAccountId == blockerAccountId &&
                b.BlockedAccountId == target.AccountId, ct);

        if (existing is not null)
        {
            return new BlockedUserResponse(
                target.AccountId,
                target.UserName,
                target.DisplayName,
                target.AvatarUrl,
                existing.CreatedAtUtc);
        }

        var block = new UserBlock(blockerAccountId, target.AccountId);
        _db.UserBlocks.Add(block);
        await _db.SaveChangesAsync(ct);

        return new BlockedUserResponse(
            target.AccountId,
            target.UserName,
            target.DisplayName,
            target.AvatarUrl,
            block.CreatedAtUtc);
    }

    public async Task<(bool Removed, string? TargetAccountId, string? TargetUsername)> UnblockByUsernameAsync(
        string blockerAccountId,
        string targetUsername,
        CancellationToken ct = default)
    {
        var clean = targetUsername?.Trim().TrimStart('@').Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            throw new ArgumentException("Username is required.", nameof(targetUsername));
        }

        var normalized = clean.ToUpperInvariant();
        var target = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName.ToUpper() == normalized, ct)
            ?? throw new KeyNotFoundException($"User '{clean}' was not found.");

        var block = await _db.UserBlocks
            .FirstOrDefaultAsync(b =>
                b.BlockerAccountId == blockerAccountId &&
                b.BlockedAccountId == target.AccountId, ct);

        if (block is null)
        {
            return (false, target.AccountId, target.UserName);
        }

        _db.UserBlocks.Remove(block);
        await _db.SaveChangesAsync(ct);

        return (true, target.AccountId, target.UserName);
    }
}
