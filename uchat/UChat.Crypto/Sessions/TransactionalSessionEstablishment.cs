using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

[SupportedOSPlatform("windows")]
public sealed class TransactionalSessionEstablishment(
    TransactionalCryptoStore store)
{
    private static string SessionKey(Guid id) =>
        $"session.v1.{id:N}";

    private static string PreKey(
        Guid deviceId, Guid keyId) =>
        $"prekey.v1.{deviceId:N}.{keyId:N}";

    private static string ConsumedKey(
        Guid deviceId, Guid keyId) =>
        $"consumed-prekey.v1.{deviceId:N}.{keyId:N}";

    private static string InitialOutboxKey(
        Guid sessionId, Guid messageId) =>
        $"initial-outbox.v1.{sessionId:N}.{messageId:N}";

    private static string InboxKey(
        Guid sessionId, Guid messageId) =>
        $"inbox.v1.{sessionId:N}.{messageId:N}";

    public InitialEncryptedMessage Initiate(
        LocalEncryptionDevice sender,
        EncryptionDeviceResponse senderDevice,
        DeviceAddress expectedRecipient,
        PreKeyBundleResponse recipient,
        string trustedRecipientIdentity,
        byte[] plaintext,
        Guid? conversationId = null)
    {
        return store.Execute(tx =>
            InitiateInTransaction(
                tx, sender, senderDevice,
                expectedRecipient, recipient,
                trustedRecipientIdentity, plaintext,
                conversationId));
    }

    internal static InitialEncryptedMessage InitiateInTransaction(
        TransactionalCryptoStore.CryptoTransaction tx,
        LocalEncryptionDevice sender,
        EncryptionDeviceResponse senderDevice,
        DeviceAddress expectedRecipient,
        PreKeyBundleResponse recipient,
        string trustedRecipientIdentity,
        byte[] plaintext,
        Guid? conversationId)
    {
            var result = SessionEstablishment.Initiate(
                sender,
                senderDevice,
                expectedRecipient,
                recipient,
                trustedRecipientIdentity,
                plaintext);

            using var session = result.Session;

            SaveSession(tx, session);

            var data = JsonSerializer.SerializeToUtf8Bytes(
                result.Message);

            try
            {
                tx.Insert(
                    InitialOutboxKey(
                        session.SessionId,
                        result.Message.Message.MessageId),
                    data);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }

            if (conversationId.HasValue)
            {
                if (conversationId.Value == Guid.Empty)
                    throw new ArgumentException(
                        "Invalid conversation ID.");

                ChatSessionRegistry.Insert(
                    tx,
                    new ChatSessionBinding(
                        conversationId.Value,
                        session.SessionId,
                        expectedRecipient.AccountId,
                        expectedRecipient.DeviceId,
                        sender.Address.DeviceId));

                EncryptedMessageHistory.Save(tx, plaintext);

                EncryptedOutbox.Insert(
                    tx,
                    new PendingEncryptedDelivery(
                        conversationId.Value,
                        expectedRecipient.DeviceId,
                        session.SessionId,
                        result.Message.Message.MessageId,
                        true,
                        EncryptedTransportCodec.Encode(
                            new EncryptedTransportPayload(
                                result.Message, null))));
            }

            return result.Message;
    }

    public byte[] Accept(
        LocalEncryptionDevice recipient,
        DeviceAddress expectedSender,
        string trustedSenderIdentity,
        InitialEncryptedMessage initial,
        DateTime utcNow,
        Guid? conversationId = null,
        Action<byte[]>? validatePlaintext = null)
    {
        ArgumentNullException.ThrowIfNull(initial);

        var handshake = initial.Handshake;

        var sessionId = handshake.SessionId;

        var signedId =
            handshake.Recipient.SignedPreKey.KeyId;

        var oneTimeId =
            handshake.Recipient.OneTimePreKey?.KeyId
            ?? throw new CryptographicException(
                "One-time PreKey is required.");

        var deviceId = recipient.Address.DeviceId;

        byte[]? plaintext = null;

        try
        {
            var result = store.Execute(tx =>
            {
                if (tx.Exists(SessionKey(sessionId)))
                    throw new CryptographicException(
                        "Session already established.");

                var consumedKey =
                    ConsumedKey(deviceId, oneTimeId);

                if (tx.Exists(consumedKey))
                    throw new CryptographicException(
                        "One-time PreKey already consumed.");

                var signedKey =
                    PreKey(deviceId, signedId);

                var oneTimeKey =
                    PreKey(deviceId, oneTimeId);

                byte[]? signedPrivate = null;
                byte[]? oneTimePrivate = null;

                try
                {
                    signedPrivate = tx.Load(signedKey)
                        ?? throw new CryptographicException(
                            "Signed PreKey not found.");

                    oneTimePrivate = tx.Load(oneTimeKey)
                        ?? throw new CryptographicException(
                            "One-time PreKey not found.");

                    var accepted =
                        SessionEstablishment.Accept(
                            recipient,
                            expectedSender,
                            trustedSenderIdentity,
                            initial,
                            signedPrivate,
                            oneTimePrivate,
                            utcNow);

                    using var session = accepted.Session;

                    plaintext = accepted.Plaintext;

                    validatePlaintext?.Invoke(plaintext);

                    if (validatePlaintext is not null)
                        EncryptedMessageHistory.Save(tx, plaintext);

                    if (conversationId.HasValue)
                    {
                        ChatSessionRegistry.Insert(
                            tx,
                            new ChatSessionBinding(
                                conversationId.Value,
                                sessionId,
                                expectedSender.AccountId,
                                expectedSender.DeviceId,
                                recipient.Address.DeviceId));
                    }

                    SaveSession(tx, session);

                    tx.Insert(
                        InboxKey(
                            sessionId,
                            initial.Message.MessageId),
                        plaintext);

                    tx.Insert(
                        consumedKey,
                        sessionId.ToByteArray());

                    if (!tx.Delete(oneTimeKey))
                        throw new CryptographicException(
                            "Cannot consume one-time PreKey.");

                    return plaintext;
                }
                finally
                {
                    if (signedPrivate is not null)
                        CryptographicOperations.ZeroMemory(
                            signedPrivate);

                    if (oneTimePrivate is not null)
                        CryptographicOperations.ZeroMemory(
                            oneTimePrivate);
                }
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

    public InitialEncryptedMessage? GetPendingInitial(
        Guid sessionId,
        Guid messageId)
    {
        return store.Execute(tx =>
        {
            var data = tx.Load(
                InitialOutboxKey(sessionId, messageId));

            if (data is null)
                return null;

            try
            {
                return JsonSerializer.Deserialize<
                    InitialEncryptedMessage>(data)
                    ?? throw new CryptographicException(
                        "Invalid initial outbox record.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        });
    }

    public bool AcknowledgeInitial(
        Guid sessionId,
        Guid messageId)
    {
        return store.Execute(tx =>
            tx.Delete(
                InitialOutboxKey(sessionId, messageId)));
    }

    private static void SaveSession(
        TransactionalCryptoStore.CryptoTransaction tx,
        DoubleRatchetSession session)
    {
        var data = session.ExportState();

        try
        {
            tx.Insert(
                SessionKey(session.SessionId),
                data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }
}




