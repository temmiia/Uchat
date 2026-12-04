using System.Security.Cryptography;
using System.Text.Json;

namespace UChat.Crypto.Protocol;

public enum EncryptedChatOperation
{
    Message = 0,
    Edit = 1,
    Delete = 2
}

public sealed record EncryptedChatContent(
    Guid ConversationId,
    Guid ClientMessageId,
    string SenderAccountId,
    Guid SenderDeviceId,
    string RecipientAccountId,
    Guid RecipientDeviceId,
    string Text,
    int Version = 1,
    EncryptedChatOperation Operation = EncryptedChatOperation.Message,
    Guid? TargetMessageId = null,
    long Revision = 0);

public static class EncryptedChatContentCodec
{
    public static byte[] Encode(EncryptedChatContent content)
    {
        Validate(content);

        return JsonSerializer.SerializeToUtf8Bytes(content);
    }

    public static EncryptedChatContent Decode(
        ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > 65536)
            throw new CryptographicException(
                "Invalid message size.");

        try
        {
            var content =
                JsonSerializer.Deserialize<EncryptedChatContent>(
                    data)
                ?? throw new CryptographicException(
                    "Missing message content.");

            Validate(content);

            return content;
        }
        catch (JsonException ex)
        {
            throw new CryptographicException(
                "Invalid message content.", ex);
        }
    }

    private static void Validate(
        EncryptedChatContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var validOperation = content.Operation switch
        {
            EncryptedChatOperation.Message =>
                content.Version == 1 &&
                content.TargetMessageId is null &&
                content.Revision == 0 &&
                !string.IsNullOrWhiteSpace(content.Text),

            EncryptedChatOperation.Edit =>
                content.Version == 2 &&
                content.TargetMessageId.HasValue &&
                content.TargetMessageId.Value != Guid.Empty &&
                content.TargetMessageId.Value != content.ClientMessageId &&
                content.Revision > 0 &&
                !string.IsNullOrWhiteSpace(content.Text),

            EncryptedChatOperation.Delete =>
                content.Version == 2 &&
                content.TargetMessageId.HasValue &&
                content.TargetMessageId.Value != Guid.Empty &&
                content.TargetMessageId.Value != content.ClientMessageId &&
                content.Revision > 0 &&
                content.Text == "",

            _ => false
        };

        if (!validOperation)
            throw new CryptographicException(
                "Invalid encrypted chat operation.");

        if (content.Version is not (1 or 2) ||
            content.ConversationId == Guid.Empty ||
            content.ClientMessageId == Guid.Empty ||
            content.SenderDeviceId == Guid.Empty ||
            content.RecipientDeviceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(content.SenderAccountId) ||
            string.IsNullOrWhiteSpace(content.RecipientAccountId) ||
            content.SenderAccountId.Length > 128 ||
            content.RecipientAccountId.Length > 128 ||
            content.Text is null ||
            content.Text.Length > 4000)
        {
            throw new CryptographicException(
                "Invalid encrypted chat content.");
        }
    }
}

public sealed record EncryptedTransportPayload(
    InitialEncryptedMessage? Initial,
    EncryptedMessageEnvelope? Message,
    int Version = 1)
{
    public EncryptedMessageEnvelope GetEnvelope()
    {
        if (Version != 1 ||
            (Initial is null) == (Message is null))
        {
            throw new CryptographicException(
                "Invalid transport envelope.");
        }

        return Initial?.Message ?? Message!;
    }
}

public static class EncryptedTransportCodec
{
    public static string Encode(
        EncryptedTransportPayload payload)
    {
        payload.GetEnvelope();

        var result = Convert.ToBase64String(
            JsonSerializer.SerializeToUtf8Bytes(payload));

        if (result.Length > 131072)
            throw new CryptographicException(
                "Transport payload is too large.");

        return result;
    }

    public static EncryptedTransportPayload Decode(string value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > 131072)
        {
            throw new CryptographicException(
                "Invalid transport size.");
        }

        try
        {
            var bytes = Convert.FromBase64String(value);

            if (Convert.ToBase64String(bytes) != value)
                throw new CryptographicException(
                    "Invalid transport encoding.");

            var payload =
                JsonSerializer.Deserialize<EncryptedTransportPayload>(
                    bytes)
                ?? throw new CryptographicException(
                    "Missing transport payload.");

            payload.GetEnvelope();

            return payload;
        }
        catch (Exception ex)
            when (ex is JsonException or FormatException)
        {
            throw new CryptographicException(
                "Invalid transport payload.", ex);
        }
    }
}

