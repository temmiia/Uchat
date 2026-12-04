using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Identity;
using UChat.Crypto.PreKeys;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Sessions;

public static class HandshakeAuthenticator
{
    public static InitialHandshake Create(
        LocalEncryptionDevice sender,
        EncryptionDeviceResponse senderDevice,
        PreKeyBundleResponse recipient,
        Guid sessionId,
        ReadOnlySpan<byte> ephemeralPublicKey,
        string trustedRecipientIdentity)
    {
        var local = sender.CreateRegistration(
            senderDevice.DeviceName);

        if (senderDevice.AccountId !=
                sender.Address.AccountId ||
            senderDevice.DeviceId != local.DeviceId ||
            senderDevice.IdentityPublicKey !=
                local.IdentityPublicKey ||
            senderDevice.AgreementPublicKey !=
                local.AgreementPublicKey ||
            senderDevice.AgreementSignature !=
                local.AgreementSignature ||
            senderDevice.ProtocolVersion !=
                local.ProtocolVersion)
        {
            throw new CryptographicException(
                "Sender device mismatch.");
        }

        PreKeyBundleValidator.Validate(
            recipient,
            new DeviceAddress(
                recipient.Device.AccountId,
                recipient.Device.DeviceId),
            DateTime.UtcNow);

        EnsureTrustedIdentity(
            recipient.Device.IdentityPublicKey,
            trustedRecipientIdentity);

        var transcript = HandshakeTranscript.ComputeHash(
            sessionId,
            senderDevice,
            recipient,
            ephemeralPublicKey);

        var signature = sender.Sign(
            CreateSignaturePayload(transcript));

        return new InitialHandshake(
            sessionId,
            senderDevice,
            recipient,
            Convert.ToBase64String(ephemeralPublicKey),
            Convert.ToBase64String(signature));
    }

    public static byte[] Verify(
        InitialHandshake handshake,
        DeviceAddress expectedSender,
        LocalEncryptionDevice recipient,
        string trustedSenderIdentity,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(handshake);

        if (handshake.ProtocolVersion !=
                KeySignaturePayload.ProtocolVersion ||
            handshake.Sender.ProtocolVersion !=
                KeySignaturePayload.ProtocolVersion ||
            handshake.Sender.AccountId !=
                expectedSender.AccountId ||
            handshake.Sender.DeviceId !=
                expectedSender.DeviceId)
        {
            throw new CryptographicException(
                "Unexpected handshake sender.");
        }

        EnsureTrustedIdentity(
            handshake.Sender.IdentityPublicKey,
            trustedSenderIdentity);

        var local = recipient.CreateRegistration(
            handshake.Recipient.Device.DeviceName);

        var target = handshake.Recipient.Device;

        if (target.AccountId !=
                recipient.Address.AccountId ||
            target.DeviceId != local.DeviceId ||
            target.IdentityPublicKey !=
                local.IdentityPublicKey ||
            target.AgreementPublicKey !=
                local.AgreementPublicKey ||
            target.AgreementSignature !=
                local.AgreementSignature)
        {
            throw new CryptographicException(
                "Unexpected handshake recipient.");
        }

        PreKeyBundleValidator.Validate(
            handshake.Recipient,
            recipient.Address,
            utcNow);

        var identity = Decode(
            handshake.Sender.IdentityPublicKey, 32);

        var agreement = Decode(
            handshake.Sender.AgreementPublicKey, 32);

        var agreementPayload =
            KeySignaturePayload.ForDeviceAgreement(
                expectedSender.AccountId,
                expectedSender.DeviceId,
                identity,
                agreement);

        var generator =
            new Ed25519IdentityKeyGenerator();

        if (!generator.Verify(
                identity,
                agreementPayload,
                Decode(
                    handshake.Sender.AgreementSignature,
                    64)))
        {
            throw new CryptographicException(
                "Invalid sender agreement signature.");
        }

        var ephemeral = Decode(
            handshake.EphemeralPublicKey, 32);

        var transcript = HandshakeTranscript.ComputeHash(
            handshake.SessionId,
            handshake.Sender,
            handshake.Recipient,
            ephemeral);

        if (!generator.Verify(
                identity,
                CreateSignaturePayload(transcript),
                Decode(handshake.Signature, 64)))
        {
            throw new CryptographicException(
                "Invalid handshake signature.");
        }

        return transcript;
    }

    private static void EnsureTrustedIdentity(
        string actual,
        string expected)
    {
        if (!CryptographicOperations.FixedTimeEquals(
                Decode(actual, 32),
                Decode(expected, 32)))
        {
            throw new CryptographicException(
                "Trusted identity key mismatch.");
        }
    }

    private static byte[] CreateSignaturePayload(
        byte[] transcript)
    {
        var prefix = Encoding.UTF8.GetBytes(
            "UChat.HandshakeSignature.v1");

        var payload =
            new byte[prefix.Length + transcript.Length];

        prefix.CopyTo(payload, 0);
        transcript.CopyTo(payload, prefix.Length);

        return payload;
    }

    private static byte[] Decode(
        string value,
        int length)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length != ((length + 2) / 3) * 4)
        {
            throw new CryptographicException(
                "Invalid handshake key.");
        }

        var result = new byte[length];

        if (!Convert.TryFromBase64String(
                value, result, out var written) ||
            written != length ||
            Convert.ToBase64String(result) != value)
        {
            throw new CryptographicException(
                "Invalid handshake encoding.");
        }

        return result;
    }
}
