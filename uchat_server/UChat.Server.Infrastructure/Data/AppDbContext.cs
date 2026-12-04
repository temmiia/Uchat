using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using UChat.Domain.Entities;
using UChat.Infrastructure.Configurations;

namespace UChat.Infrastructure.Data;

// Main EF Core database context for UChat
public class AppDbContext : DbContext
{
    public DbSet<EncryptionSessionBinding> EncryptionSessionBindings
        => Set<EncryptionSessionBinding>();

    public DbSet<EncryptionBindingChallenge> EncryptionBindingChallenges
        => Set<EncryptionBindingChallenge>();

    public DbSet<EncryptedDelivery> EncryptedDeliveries
        => Set<EncryptedDelivery>();

    public DbSet<EncryptionDevice> EncryptionDevices
        => Set<EncryptionDevice>();

    public DbSet<EncryptionPreKey> EncryptionPreKeys
        => Set<EncryptionPreKey>();

    public AppDbContext()
    {
    }
    public DbSet<UsedRefreshToken> UsedRefreshTokens
    => Set<UsedRefreshToken>();

    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }
    public DbSet<AccountSecurity> AccountSecurity
    => Set<AccountSecurity>();

    public DbSet<RecoveryCode> RecoveryCodes
        => Set<RecoveryCode>();

    public DbSet<AccountSession> AccountSessions =>
    Set<AccountSession>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserBlock> UserBlocks => Set<UserBlock>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> Members => Set<ConversationMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<PinnedMessage> PinnedMessages => Set<PinnedMessage>();
    public DbSet<MessageReceipt> MessageReceipts => Set<MessageReceipt>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var appDataDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dbDir = Path.Combine(appDataDir, "UChat");
            Directory.CreateDirectory(dbDir);
            var dbPath = Path.Combine(dbDir, "uchat.db");
            optionsBuilder.UseSqlite($"Data Source={dbPath}");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        EncryptedDeliveryConfiguration.Configure(modelBuilder);

        modelBuilder.ApplyConfiguration(
            new EncryptionDeviceConfiguration());

        modelBuilder.ApplyConfiguration(
            new EncryptionPreKeyConfiguration());

        modelBuilder.ApplyConfiguration(
            new UsedRefreshTokenConfiguration());

        // Apply entity configurations
        modelBuilder.ApplyConfiguration(
            new AccountSessionConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new UserBlockConfiguration());
        modelBuilder.ApplyConfiguration(new ConversationConfiguration());
        modelBuilder.ApplyConfiguration(new ConversationMemberConfiguration());
        modelBuilder.ApplyConfiguration(new MessageConfiguration());
        modelBuilder.ApplyConfiguration(new PinnedMessageConfiguration());
        modelBuilder.ApplyConfiguration(new MessageReceiptConfiguration());

        modelBuilder.Entity<AccountSecurity>(entity =>
{
    entity.ToTable("AccountSecurity");

    entity.HasKey(x => x.AccountId);

    entity.HasOne(x => x.User)
        .WithOne()
        .HasForeignKey<AccountSecurity>(x => x.AccountId)
        .OnDelete(DeleteBehavior.Cascade);
});

        modelBuilder.Entity<RecoveryCode>(entity =>
        {
            entity.ToTable("RecoveryCodes");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.CodeHash)
                .HasMaxLength(64)
                .IsRequired();

            entity.HasIndex(x => new
            {
                x.AccountId,
                x.CodeHash
            }).IsUnique();

            entity.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Value converter for DateTime to guarantee UTC DateTimeKind upon read from SQLite
        var utcConverter = new ValueConverter<DateTime, DateTime>(
            v => v.ToUniversalTime(),
            v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        var nullableUtcConverter = new ValueConverter<DateTime?, DateTime?>(
            v => v.HasValue ? v.Value.ToUniversalTime() : v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTime))
                {
                    property.SetValueConverter(utcConverter);
                }
                else if (property.ClrType == typeof(DateTime?))
                {
                    property.SetValueConverter(nullableUtcConverter);
                }
            }
        }
    }

    public override int SaveChanges()
    {
        ValidateAccountIdImmutability();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ValidateAccountIdImmutability();
        return base.SaveChangesAsync(cancellationToken);
    }

    // 3rd layer of defense: interceptor ensuring AccountId can never be tampered with
    private void ValidateAccountIdImmutability()
    {
        var modifiedUsers = ChangeTracker.Entries<User>()
            .Where(e => e.State == EntityState.Modified);

        foreach (var entry in modifiedUsers)
        {
            var accountIdProp = entry.Property(u => u.AccountId);
            if (accountIdProp.IsModified && !string.Equals(accountIdProp.OriginalValue, accountIdProp.CurrentValue, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Violation of domain invariant: AccountId is immutable and cannot be modified.");
            }
        }
    }
}


