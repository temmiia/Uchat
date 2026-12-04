using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

public sealed record PendingEncryptedDelivery(
    Guid ConversationId,
    Guid RecipientDeviceId,
    Guid SessionId,
    Guid MessageId,
    bool IsInitial,
    string Payload);

[SupportedOSPlatform("windows")]
public sealed class EncryptedOutbox(
    TransactionalCryptoStore store)
{
    private const string Prefix = "delivery-outbox.v1.";

    internal static void Insert(
        TransactionalCryptoStore.CryptoTransaction tx,
        PendingEncryptedDelivery delivery)
    {
        tx.Insert(
            Prefix + delivery.MessageId.ToString("N"),
            JsonSerializer.SerializeToUtf8Bytes(delivery));
    }

    public PendingEncryptedDelivery[] GetPending()
    {
        return store.Execute(tx =>
        {
            var result =
                new List<PendingEncryptedDelivery>();

            foreach (var key in tx.ListKeys(Prefix))
            {
                var data = tx.Load(key)
                    ?? throw new CryptographicException(
                        "Missing outbox record.");

                try
                {
                    result.Add(
                        JsonSerializer.Deserialize<
                            PendingEncryptedDelivery>(data)
                        ?? throw new CryptographicException(
                            "Invalid outbox record."));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(data);
                }
            }

            return result.ToArray();
        });
    }

    public void Acknowledge(
        PendingEncryptedDelivery delivery)
    {
        store.Execute(tx =>
        {
            var prefix = delivery.IsInitial
                ? "initial-outbox.v1."
                : "outbox.v1.";

            tx.Delete(
                $"{prefix}{delivery.SessionId:N}.{delivery.MessageId:N}");

            tx.Delete(
                Prefix + delivery.MessageId.ToString("N"));

            return true;
        });
    }
}
