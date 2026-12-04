using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

[SupportedOSPlatform("windows")]
public sealed class TransactionalRatchetService(
    TransactionalCryptoStore store)
{
    private static string SessionKey(Guid id) =>
        $"session.v1.{id:N}";

    private static string OutboxKey(
        Guid sessionId, Guid messageId) =>
        $"outbox.v1.{sessionId:N}.{messageId:N}";

    private static string InboxKey(
        Guid sessionId, Guid messageId) =>
        $"inbox.v1.{sessionId:N}.{messageId:N}";

    public void Create(DoubleRatchetSession session)
    {
        store.Execute(tx =>
        {
            SaveSession(tx, session, insert: true);
            return true;
        });
    }

    public EncryptedMessageEnvelope Encrypt(
        Guid sessionId,
        byte[] plaintext,
        Guid? conversationId = null,
        Guid? recipientDeviceId = null)
    {
        return store.Execute(tx =>
            EncryptInTransaction(
                tx, sessionId, plaintext,
                conversationId, recipientDeviceId));
    }

    internal static EncryptedMessageEnvelope EncryptInTransaction(
        TransactionalCryptoStore.CryptoTransaction tx,
        Guid sessionId,
        byte[] plaintext,
        Guid? conversationId,
        Guid? recipientDeviceId)
    {
            using var session =
                LoadSession(tx, sessionId);

            var envelope = session.Encrypt(plaintext);

            SaveSession(tx, session);

            tx.Insert(
                OutboxKey(
                    sessionId,
                    envelope.MessageId),
                JsonSerializer.SerializeToUtf8Bytes(
                    envelope));

            if (conversationId.HasValue != recipientDeviceId.HasValue)
                throw new ArgumentException(
                    "Incomplete delivery address.");

            if (conversationId.HasValue)
            {
                if (conversationId.Value == Guid.Empty ||
                    recipientDeviceId!.Value == Guid.Empty)
                    throw new ArgumentException(
                        "Invalid delivery address.");

                EncryptedMessageHistory.Save(tx, plaintext);

                EncryptedOutbox.Insert(
                    tx,
                    new PendingEncryptedDelivery(
                        conversationId.Value,
                        recipientDeviceId.Value,
                        sessionId,
                        envelope.MessageId,
                        false,
                        EncryptedTransportCodec.Encode(
                            new EncryptedTransportPayload(
                                null, envelope))));
            }

            return envelope;
    }

    public byte[] Decrypt(
        Guid sessionId,
        EncryptedMessageEnvelope envelope,
        Action<byte[]>? validatePlaintext = null)
    {
        byte[]? plaintext = null;

        try
        {
            var result = store.Execute(tx =>
            {
                var inboxKey = InboxKey(
                    sessionId,
                    envelope.MessageId);

                if (tx.Exists(inboxKey))
                    throw new CryptographicException(
                        "Message already processed.");

                using var session =
                    LoadSession(tx, sessionId);

                plaintext = session.Decrypt(envelope);

                validatePlaintext?.Invoke(plaintext);

                if (validatePlaintext is not null)
                    EncryptedMessageHistory.Save(tx, plaintext);

                SaveSession(tx, session);

                tx.Insert(inboxKey, plaintext);

                return plaintext;
            });

            plaintext = null;

            return result;
        }
        finally
        {
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(
                    plaintext);
        }
    }

    public EncryptedMessageEnvelope? GetPendingMessage(
        Guid sessionId,
        Guid messageId)
    {
        return store.Execute(tx =>
        {
            var data = tx.Load(
                OutboxKey(sessionId, messageId));

            return data is null
                ? null
                : JsonSerializer.Deserialize<
                    EncryptedMessageEnvelope>(data)
                    ?? throw new CryptographicException(
                        "Invalid outbox record.");
        });
    }

    public byte[]? GetReceivedMessage(
        Guid sessionId,
        Guid messageId)
    {
        return store.Execute(tx =>
            tx.Load(InboxKey(sessionId, messageId)));
    }

    public bool AcknowledgeDelivery(
        Guid sessionId,
        Guid messageId)
    {
        return store.Execute(tx =>
            tx.Delete(OutboxKey(
                sessionId, messageId)));
    }

    private static DoubleRatchetSession LoadSession(
        TransactionalCryptoStore.CryptoTransaction tx,
        Guid sessionId)
    {
        var data = tx.Load(SessionKey(sessionId))
            ?? throw new CryptographicException(
                "Session not found.");

        try
        {
            return DoubleRatchetSession.Restore(
                data, sessionId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    private static void SaveSession(
        TransactionalCryptoStore.CryptoTransaction tx,
        DoubleRatchetSession session,
        bool insert = false)
    {
        var data = session.ExportState();

        try
        {
            var key = SessionKey(session.SessionId);

            if (insert)
                tx.Insert(key, data);
            else
                tx.Save(key, data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }
}




