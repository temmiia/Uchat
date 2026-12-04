using Microsoft.EntityFrameworkCore;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public static class EncryptedDeliveryConfiguration
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<EncryptionSessionBinding>(e =>
        {
            e.ToTable("EncryptionSessionBindings");

            e.HasKey(x => x.SessionId);

            e.Property(x => x.SessionId)
                .ValueGeneratedNever();

            e.HasOne<AccountSession>()
                .WithMany()
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<EncryptionDevice>()
                .WithMany()
                .HasForeignKey(x => x.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<EncryptionBindingChallenge>(e =>
        {
            e.ToTable("EncryptionBindingChallenges");

            e.HasKey(x => x.ChallengeId);

            e.Property(x => x.ChallengeId)
                .ValueGeneratedNever();

            e.Property(x => x.Nonce)
                .HasMaxLength(44)
                .IsRequired();

            e.HasIndex(x => x.SessionId)
                .IsUnique();

            e.HasOne<AccountSession>()
                .WithMany()
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<EncryptionDevice>()
                .WithMany()
                .HasForeignKey(x => x.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<EncryptedDelivery>(e =>
        {
            e.ToTable("EncryptedDeliveries");

            e.HasKey(x => x.Id);

            e.Property(x => x.Id)
                .ValueGeneratedOnAdd();

            e.Property(x => x.Payload)
                .HasMaxLength(131072)
                .IsRequired();

            e.Property(x => x.PayloadHash)
                .HasMaxLength(64)
                .IsRequired();

            e.HasIndex(x => new
            {
                x.SenderDeviceId,
                x.RecipientDeviceId,
                x.MessageId
            }).IsUnique();

            e.HasIndex(x => new
            {
                x.RecipientDeviceId,
                x.AcknowledgedAtUtc,
                x.Id
            });

            e.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<EncryptionDevice>()
                .WithMany()
                .HasForeignKey(x => x.SenderDeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne<EncryptionDevice>()
                .WithMany()
                .HasForeignKey(x => x.RecipientDeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
