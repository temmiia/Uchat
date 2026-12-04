using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UChat.Domain.Entities;

namespace UChat.Infrastructure.Configurations;

public class MessageReceiptConfiguration : IEntityTypeConfiguration<MessageReceipt>
{
    public void Configure(EntityTypeBuilder<MessageReceipt> builder)
    {
        builder.ToTable("MessageReceipts");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
            .ValueGeneratedOnAdd();

        builder.Property(r => r.ConversationId)
            .IsRequired();

        builder.Property(r => r.MessageId)
            .IsRequired();

        builder.Property(r => r.AccountId)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(r => r.DeliveredAtUtc);
        builder.Property(r => r.ReadAtUtc);

        builder.HasIndex(r => new { r.ConversationId, r.MessageId, r.AccountId })
            .IsUnique();

        builder.HasIndex(r => new { r.ConversationId, r.AccountId });

        builder.HasOne(r => r.Conversation)
            .WithMany()
            .HasForeignKey(r => r.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.User)
            .WithMany()
            .HasForeignKey(r => r.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
