
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

// EF Core configuration for the User entity
public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");

        // Primary key
        builder.HasKey(u => u.AccountId);

        builder.Property(u => u.AccountId)
            .HasMaxLength(64)
            .IsRequired()
            .ValueGeneratedNever();

        // Prevent AccountId modification after the entity is saved
        builder.Property(u => u.AccountId)
            .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);

        // Username with case-insensitive uniqueness for ASCII characters
        builder.Property(u => u.UserName)
            .HasMaxLength(32)
            .IsRequired()
            .UseCollation("NOCASE");

        builder.HasIndex(u => u.UserName)
            .IsUnique();

        // User's display name
        builder.Property(u => u.DisplayName)
            .HasMaxLength(64)
            .IsRequired();

        // Hashed password
        builder.Property(u => u.PasswordHash)
            .HasMaxLength(256)
            .IsRequired();

        // User avatar URL
        builder.Property(u => u.AvatarUrl)
            .HasMaxLength(512);

        // User profile biography
        builder.Property(u => u.Bio)
            .HasMaxLength(256);

        // User custom status message
        builder.Property(u => u.StatusMessage)
            .HasMaxLength(128);

        // UI theme preference (e.g. Dark Magic, Midnight Blue)
        builder.Property(u => u.Theme)
            .HasMaxLength(64);

        // Mascot color preference (e.g. Pink, Purple, Green, Blue)
        builder.Property(u => u.MascotColor)
            .HasMaxLength(32);

        // Mascot hat preference (e.g. Witch, Luffy, Christmas, None)
        builder.Property(u => u.MascotHat)
            .HasMaxLength(32);

        // Profile accent / banner color (e.g. #7C3AED)
        builder.Property(u => u.AccentColor)
            .HasMaxLength(32);

        // Extensible custom preferences JSON
        builder.Property(u => u.CustomPreferences)
            .HasMaxLength(4096);

        // Last seen timestamp (UTC)
        builder.Property(u => u.LastSeenAtUtc);

        // Account creation timestamp
        builder.Property(u => u.CreatedAtUtc)
            .IsRequired();

        // Last account update timestamp
        builder.Property(u => u.UpdatedAtUtc);
    }
}
