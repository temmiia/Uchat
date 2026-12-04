using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public class PinnedMessageConfiguration : IEntityTypeConfiguration<PinnedMessage>
{
    public void Configure(EntityTypeBuilder<PinnedMessage> builder)
    {
        builder.ToTable("PinnedMessages");

        builder.HasKey(p => p.PinId);
        builder.Property(p => p.PinId)
            .ValueGeneratedNever();

        builder.Property(p => p.ConversationId)
            .IsRequired();

        builder.Property(p => p.MessageId)
            .IsRequired();

        builder.Property(p => p.PinnedByAccountId)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(p => p.PinnedAtUtc)
            .IsRequired();

        builder.HasIndex(p => new { p.ConversationId, p.MessageId })
            .IsUnique();

        builder.HasIndex(p => new { p.ConversationId, p.PinnedAtUtc });

        builder.HasOne(p => p.Conversation)
            .WithMany()
            .HasForeignKey(p => p.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(p => p.PinnedBy)
            .WithMany()
            .HasForeignKey(p => p.PinnedByAccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
