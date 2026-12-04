using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public sealed class UsedRefreshTokenConfiguration
    : IEntityTypeConfiguration<UsedRefreshToken>
{
    public void Configure(
        EntityTypeBuilder<UsedRefreshToken> builder)
    {
        builder.ToTable("UsedRefreshTokens");

        builder.HasKey(x => x.TokenHash);

        builder.Property(x => x.TokenHash)
            .HasMaxLength(64)
            .IsRequired()
            .ValueGeneratedNever();

        builder.Property(x => x.UsedAtUtc)
            .IsRequired();

        builder.HasIndex(x => x.SessionId);

        builder.HasOne(x => x.Session)
            .WithMany()
            .HasForeignKey(x => x.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
