namespace UChat.Application.Messages;

public sealed record ReplyPreviewResponse(
    Guid MessageId,
    string SenderAccountId,
    string? SenderDisplayName,
    string Content,
    bool IsDeleted,
    DateTime CreatedAtUtc);

public sealed record MessageResponse(
    Guid MessageId,
    Guid ConversationId,
    string SenderAccountId,
    string Content,
    DateTime CreatedAtUtc,
    DateTime? EditedAtUtc,
    string? ClientMessageId,
    DateTime? ServerReceivedAtUtc = null,
    string? SenderDisplayName = null,
    string? SenderAvatarUrl = null,
    Guid? ReplyToMessageId = null,
    ReplyPreviewResponse? ReplyTo = null,
    string Status = "Sent",
    DateTime? DeliveredAtUtc = null,
    DateTime? ReadAtUtc = null);
