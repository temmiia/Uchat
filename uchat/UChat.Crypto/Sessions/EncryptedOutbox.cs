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
    string Payload,
    long Sequence = 0,
    Guid? ClientMessageId = null);

[SupportedOSPlatform("windows")]
public sealed class EncryptedOutbox(
    TransactionalCryptoStore store)
{
    private const string Prefix = "delivery-outbox.v1.";
    private const string SequenceKey = "delivery-sequence.v1";

    private static string LegacyKey(
        PendingEncryptedDelivery delivery) =>
        Prefix + delivery.MessageId.ToString("N");

    private static string DeliveryKey(
        PendingEncryptedDelivery delivery) =>
        $"{Prefix}{delivery.RecipientDeviceId:N}." +
        $"{delivery.SessionId:N}.{delivery.MessageId:N}";

    internal static void Insert(
        TransactionalCryptoStore.CryptoTransaction tx,
        PendingEncryptedDelivery delivery)
    {
        if (delivery.ConversationId == Guid.Empty ||
            delivery.RecipientDeviceId == Guid.Empty ||
            delivery.SessionId == Guid.Empty ||
            delivery.MessageId == Guid.Empty)
        {
            throw new CryptographicException(
                "Invalid delivery address.");
        }

        var envelope = EncryptedTransportCodec
            .Decode(delivery.Payload)
            .GetEnvelope();

        if (envelope.MessageId != delivery.MessageId ||
            envelope.Header.SessionId != delivery.SessionId)
        {
            throw new CryptographicException(
                "Invalid delivery envelope.");
        }

        var counter = tx.Load(SequenceKey);

        long sequence;

        try
        {
            if (counter is not null &&
                counter.Length != sizeof(long))
            {
                throw new CryptographicException(
                    "Invalid outbox sequence.");
            }

            var previous = counter is null
                ? 0L
                : BitConverter.ToInt64(counter);

            if (previous < 0)
                throw new CryptographicException(
                    "Invalid outbox sequence.");

            sequence = checked(previous + 1);
        }
        finally
        {
            if (counter is not null)
                CryptographicOperations.ZeroMemory(counter);
        }

        tx.Save(
            SequenceKey,
            BitConverter.GetBytes(sequence));

        var record = delivery with
        {
            Sequence = sequence
        };

        var data = JsonSerializer.SerializeToUtf8Bytes(record);

        try
        {
            tx.Insert(DeliveryKey(record), data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    private static PendingEncryptedDelivery Read(
        TransactionalCryptoStore.CryptoTransaction tx,
        string key)
    {
        var data = tx.Load(key)
            ?? throw new CryptographicException(
                "Missing outbox record.");

        try
        {
            var delivery = JsonSerializer.Deserialize<
                PendingEncryptedDelivery>(data)
                ?? throw new CryptographicException(
                    "Invalid outbox record.");

            if (delivery.Sequence < 0 ||
                (key != LegacyKey(delivery) &&
                 key != DeliveryKey(delivery)))
            {
                throw new CryptographicException(
                    "Invalid outbox record address.");
            }

            return delivery;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public PendingEncryptedDelivery[] GetPending()
    {
        return store.Execute(tx =>
        {
            var result = new List<PendingEncryptedDelivery>();

            foreach (var key in tx.ListKeys(Prefix))
                result.Add(Read(tx, key));

            return result
                .OrderBy(x => x.Sequence == 0 ? 0 : 1)
                .ThenBy(x => x.Sequence)
                .ThenByDescending(x => x.IsInitial)
                .ThenBy(x => x.Sequence == 0
                    ? EncryptedTransportCodec
                        .Decode(x.Payload)
                        .GetEnvelope()
                        .Header.MessageNumber
                    : 0)
                .ThenBy(x => x.MessageId)
                .ToArray();
        });
    }

    public void Acknowledge(
        PendingEncryptedDelivery delivery)
    {
        store.Execute(tx =>
        {
            var key = DeliveryKey(delivery);

            if (!tx.Exists(key))
                key = LegacyKey(delivery);

            if (!tx.Exists(key))
                return false;

            var stored = Read(tx, key);

            if (stored != delivery)
            {
                throw new CryptographicException(
                    "Delivery acknowledgement mismatch.");
            }

            var prefix = stored.IsInitial
                ? "initial-outbox.v1."
                : "outbox.v1.";

            tx.Delete(
                $"{prefix}{stored.SessionId:N}.{stored.MessageId:N}");

            tx.Delete(key);

            return true;
        });
    }
}
