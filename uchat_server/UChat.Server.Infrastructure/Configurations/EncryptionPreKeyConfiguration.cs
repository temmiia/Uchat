using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public sealed class EncryptionPreKeyConfiguration
    : IEntityTypeConfiguration<EncryptionPreKey>
{
    public void Configure(
        EntityTypeBuilder<EncryptionPreKey> builder)
    {
        builder.ToTable("EncryptionPreKeys");

        builder.HasKey(x => new
        {
            x.DeviceId,
            x.KeyId
        });

        builder.Property(x => x.KeyId)
            .ValueGeneratedNever();

        builder.Property(x => x.PublicKey)
            .HasMaxLength(44)
            .IsRequired();

        builder.Property(x => x.Signature)
            .HasMaxLength(88)
            .IsRequired();

        builder.Property(x => x.ConsumedAtUtc)
            .IsConcurrencyToken();

        builder.HasIndex(x => new
        {
            x.DeviceId,
            x.IsOneTime,
            x.ConsumedAtUtc,
            x.ExpiresAtUtc
        });

        builder.HasIndex(x => new { x.DeviceId, x.PublicKey })
            .IsUnique();

        builder.HasOne(x => x.Device)
            .WithMany()
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

