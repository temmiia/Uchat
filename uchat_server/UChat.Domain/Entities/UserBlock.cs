namespace UChat.Domain.Entities;

// Block relationship between two users (Blocker blocks Blocked)
public class UserBlock
{
    private UserBlock()
    {
    }

    public UserBlock(string blockerAccountId, string blockedAccountId, Guid? blockId = null)
    {
        if (string.IsNullOrWhiteSpace(blockerAccountId))
        {
            throw new ArgumentException("BlockerAccountId cannot be null or whitespace.", nameof(blockerAccountId));
        }

        if (string.IsNullOrWhiteSpace(blockedAccountId))
        {
            throw new ArgumentException("BlockedAccountId cannot be null or whitespace.", nameof(blockedAccountId));
        }

        if (string.Equals(blockerAccountId, blockedAccountId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Cannot block yourself.", nameof(blockedAccountId));
        }

        BlockId = blockId ?? Guid.NewGuid();
        BlockerAccountId = blockerAccountId;
        BlockedAccountId = blockedAccountId;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public Guid BlockId { get; private init; } = Guid.NewGuid();
    public string BlockerAccountId { get; set; } = string.Empty;
    public string BlockedAccountId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private init; } = DateTime.UtcNow;

    public User Blocker { get; set; } = null!;
    public User Blocked { get; set; } = null!;
}
