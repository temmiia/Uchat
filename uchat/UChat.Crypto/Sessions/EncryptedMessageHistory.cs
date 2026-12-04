using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

public sealed record EncryptedHistoryEntry(
    EncryptedChatContent Content,
    DateTime CreatedAtUtc,
    DateTime? EditedAtUtc = null,
    long Revision = 0);

[SupportedOSPlatform("windows")]
public sealed class EncryptedMessageHistory(
    TransactionalCryptoStore store)
{
    private const string Prefix = "chat-history.v1.";

    internal static void Save(
        TransactionalCryptoStore.CryptoTransaction tx,
        byte[] plaintext)
    {
        var content = EncryptedChatContentCodec.Decode(plaintext);

        var key =
            $"{Prefix}{content.ConversationId:N}.{content.ClientMessageId:N}";

        if (tx.Exists(key))
        {
            var existingData = tx.Load(key)
                ?? throw new CryptographicException(
                    "Missing history record.");

            try
            {
                var existing =
                    JsonSerializer.Deserialize<EncryptedHistoryEntry>(
                        existingData)
                    ?? throw new CryptographicException(
                        "Invalid history record.");

                if ((existing.Content.Version == 4) !=
                    (content.Version == 4))
                {
                    throw new CryptographicException(
                        "Conflicting message encryption mode.");
                }

                var normalized = content with
                {
                    RecipientDeviceId =
                        existing.Content.RecipientDeviceId,
                    DeliveryAccountId =
                        existing.Content.DeliveryAccountId,
                    Version = existing.Content.Version
                };

                if (existing.Content != normalized)
                {
                    throw new CryptographicException(
                        "Conflicting logical message ID.");
                }

                return;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    existingData);
            }
        }

        var entry = new EncryptedHistoryEntry(
            content, DateTime.UtcNow);

        var data = JsonSerializer.SerializeToUtf8Bytes(entry);

        try
        {
            tx.Insert(key, data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public EncryptedHistoryEntry[] Load(Guid conversationId)
    {
        return store.Execute(tx =>
        {
            var result = new List<EncryptedHistoryEntry>();

            foreach (var key in tx.ListKeys(
                $"{Prefix}{conversationId:N}."))
            {
                var data = tx.Load(key);

                if (data is null)
                    continue;

                try
                {
                    var entry =
                        JsonSerializer.Deserialize<EncryptedHistoryEntry>(
                            data)
                        ?? throw new CryptographicException(
                            "Invalid history entry.");

                    result.Add(entry);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(data);
                }
            }

            return EncryptedHistoryProjection.Apply(result);
        });
    }
}




