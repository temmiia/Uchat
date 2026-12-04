using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public sealed class EncryptionDeviceConfiguration
    : IEntityTypeConfiguration<EncryptionDevice>
{
    public void Configure(
        EntityTypeBuilder<EncryptionDevice> builder)
    {
        builder.ToTable("EncryptionDevices");

        builder.HasKey(x => x.DeviceId);

        builder.Property(x => x.DeviceId)
            .ValueGeneratedNever();

        builder.Property(x => x.AccountId)
            .IsRequired();

        builder.Property(x => x.DeviceName)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.IdentityPublicKey)
            .HasMaxLength(44)
            .IsRequired();

        builder.Property(x => x.AgreementPublicKey)
            .HasMaxLength(44)
            .IsRequired();

        builder.Property(x => x.AgreementSignature)
            .HasMaxLength(88)
            .IsRequired();

        builder.Property(x => x.RevokedAtUtc)
            .IsConcurrencyToken();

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
