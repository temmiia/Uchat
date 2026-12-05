namespace UChat.Crypto.Protocol;

public sealed record SendEncryptedDeliveryRequest(
    Guid MessageId,
    Guid ConversationId,
    Guid RecipientDeviceId,
    string Payload,
    Guid? ClientMessageId = null);

public sealed record EncryptedDeliveryResponse(
    long Id,
    Guid MessageId,
    Guid ConversationId,
    Guid SenderDeviceId,
    Guid RecipientDeviceId,
    string Payload,
    DateTime CreatedAtUtc);

public sealed record EncryptedDeliveryReceipt(
    long Id,
    Guid MessageId,
    DateTime CreatedAtUtc,
    DateTime? AcknowledgedAtUtc);
