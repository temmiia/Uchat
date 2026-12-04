using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public class UserBlockConfiguration : IEntityTypeConfiguration<UserBlock>
{
    public void Configure(EntityTypeBuilder<UserBlock> builder)
    {
        builder.ToTable("UserBlocks");

        builder.HasKey(b => b.BlockId);
        builder.Property(b => b.BlockId)
            .ValueGeneratedNever();

        builder.Property(b => b.BlockerAccountId)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(b => b.BlockedAccountId)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(b => b.CreatedAtUtc)
            .IsRequired();

        builder.HasIndex(b => new { b.BlockerAccountId, b.BlockedAccountId })
            .IsUnique();

        builder.HasIndex(b => b.BlockedAccountId);

        builder.HasOne(b => b.Blocker)
            .WithMany()
            .HasForeignKey(b => b.BlockerAccountId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(b => b.Blocked)
            .WithMany()
            .HasForeignKey(b => b.BlockedAccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
