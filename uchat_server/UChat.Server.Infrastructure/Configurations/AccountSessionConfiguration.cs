using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public sealed class AccountSessionConfiguration
    : IEntityTypeConfiguration<AccountSession>
{
    public void Configure(
        EntityTypeBuilder<AccountSession> builder)
    {
        builder.ToTable("AccountSessions");

        builder.HasKey(x => x.SessionId);

        builder.Property(x => x.AccountId)
            .IsRequired();

        builder.Property(x => x.DeviceName)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.IpAddress)
            .HasMaxLength(64);

        builder.Property(x => x.UserAgent)
            .HasMaxLength(512);

        builder.Property(x => x.RefreshTokenHash)
            .HasMaxLength(64)
            .IsRequired()
            .IsConcurrencyToken();

        builder.Property(x => x.RevokedAtUtc)
            .IsConcurrencyToken();

        builder.HasIndex(x => x.RefreshTokenHash)
            .IsUnique();

        builder.HasIndex(x => new
        {
            x.AccountId,
            x.RevokedAtUtc
        });

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
