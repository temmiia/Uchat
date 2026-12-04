using System.Security.Cryptography;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Sessions;

public static class SessionEstablishment
{
    public static (
        DoubleRatchetSession Session,
        InitialEncryptedMessage Message) Initiate(
            LocalEncryptionDevice sender,
            EncryptionDeviceResponse senderDevice,
            DeviceAddress expectedRecipient,
            PreKeyBundleResponse recipient,
            string trustedRecipientIdentity,
            ReadOnlySpan<byte> plaintext)
    {
        if (recipient.Device.AccountId !=
                expectedRecipient.AccountId ||
            recipient.Device.DeviceId !=
                expectedRecipient.DeviceId)
        {
            throw new CryptographicException(
                "Unexpected recipient device.");
        }

        if (recipient.OneTimePreKey is null)
            throw new CryptographicException(
                "One-time PreKey is required.");

        var sessionId = Guid.NewGuid();

        var ephemeralPrivate =
            X25519KeyAgreement.GeneratePrivateKey();

        byte[]? root = null;
        DoubleRatchetSession? session = null;

        try
        {
            var ephemeralPublic =
                X25519KeyAgreement.GetPublicKey(
                    ephemeralPrivate);

            var handshake =
                HandshakeAuthenticator.Create(
                    sender,
                    senderDevice,
                    recipient,
                    sessionId,
                    ephemeralPublic,
                    trustedRecipientIdentity);

            var transcript =
                HandshakeTranscript.ComputeHash(
                    sessionId,
                    senderDevice,
                    recipient,
                    ephemeralPublic);

            var signedPublic =
                Convert.FromBase64String(
                    recipient.SignedPreKey.PublicKey);

            root = InitialKeyAgreement.Initiate(
                sender,
                ephemeralPrivate,
                Convert.FromBase64String(
                    recipient.Device.AgreementPublicKey),
                signedPublic,
                Convert.FromBase64String(
                    recipient.OneTimePreKey.PublicKey),
                transcript);

            session =
                DoubleRatchetSession.CreateInitiator(
                    sessionId,
                    root,
                    transcript,
                    signedPublic);

            var encrypted = session.Encrypt(plaintext);

            var result = (
                session,
                new InitialEncryptedMessage(
                    handshake, encrypted));

            session = null;

            return result;
        }
        finally
        {
            session?.Dispose();

            CryptographicOperations.ZeroMemory(
                ephemeralPrivate);

            if (root is not null)
                CryptographicOperations.ZeroMemory(root);
        }
    }

    public static (
        DoubleRatchetSession Session,
        byte[] Plaintext) Accept(
            LocalEncryptionDevice recipient,
            DeviceAddress expectedSender,
            string trustedSenderIdentity,
            InitialEncryptedMessage initial,
            ReadOnlySpan<byte> signedPreKeyPrivate,
            ReadOnlySpan<byte> oneTimePreKeyPrivate,
            DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(initial);

        var handshake = initial.Handshake;

        if (initial.Message.Header.SessionId !=
                handshake.SessionId ||
            initial.Message.Header.MessageNumber != 0 ||
            initial.Message.Header.PreviousChainLength != 0)
        {
            throw new CryptographicException(
                "Invalid initial message header.");
        }

        var transcript =
            HandshakeAuthenticator.Verify(
                handshake,
                expectedSender,
                recipient,
                trustedSenderIdentity,
                utcNow);

        var bundle = handshake.Recipient;

        if (bundle.OneTimePreKey is null)
            throw new CryptographicException(
                "One-time PreKey is required.");

        EnsureMatchingKey(
            signedPreKeyPrivate,
            bundle.SignedPreKey.PublicKey);

        EnsureMatchingKey(
            oneTimePreKeyPrivate,
            bundle.OneTimePreKey.PublicKey);

        byte[]? root = null;
        DoubleRatchetSession? session = null;

        try
        {
            root = InitialKeyAgreement.Respond(
                recipient,
                signedPreKeyPrivate,
                oneTimePreKeyPrivate,
                Convert.FromBase64String(
                    handshake.Sender.AgreementPublicKey),
                Convert.FromBase64String(
                    handshake.EphemeralPublicKey),
                transcript);

            session =
                DoubleRatchetSession.CreateResponder(
                    handshake.SessionId,
                    root,
                    transcript,
                    signedPreKeyPrivate);

            var plaintext =
                session.Decrypt(initial.Message);

            var result = (session, plaintext);

            session = null;

            return result;
        }
        finally
        {
            session?.Dispose();

            if (root is not null)
                CryptographicOperations.ZeroMemory(root);
        }
    }

    private static void EnsureMatchingKey(
        ReadOnlySpan<byte> privateKey,
        string expectedPublicKey)
    {
        var actual =
            X25519KeyAgreement.GetPublicKey(privateKey);

        var expected =
            Convert.FromBase64String(expectedPublicKey);

        if (!CryptographicOperations.FixedTimeEquals(
                actual, expected))
        {
            throw new CryptographicException(
                "Local PreKey does not match handshake.");
        }
    }
}
