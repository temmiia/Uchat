using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Sessions;

public static class InitialKeyAgreement
{
    private static readonly byte[] Info =
        Encoding.UTF8.GetBytes(
            "UChat.InitialKeyAgreement.v1");

    public static byte[] Initiate(
        LocalEncryptionDevice sender,
        ReadOnlySpan<byte> ephemeralPrivateKey,
        ReadOnlySpan<byte> recipientAgreementPublicKey,
        ReadOnlySpan<byte> recipientSignedPreKey,
        ReadOnlySpan<byte> recipientOneTimePreKey,
        ReadOnlySpan<byte> transcriptHash)
    {
        ValidateContext(transcriptHash);

        var secrets = new byte[128];

        try
        {
            CopySecret(
                sender.DeriveSharedSecret(
                    recipientSignedPreKey),
                secrets, 0);

            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    ephemeralPrivateKey,
                    recipientAgreementPublicKey),
                secrets, 32);

            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    ephemeralPrivateKey,
                    recipientSignedPreKey),
                secrets, 64);

            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    ephemeralPrivateKey,
                    recipientOneTimePreKey),
                secrets, 96);

            return KeyDerivation.DeriveKey(
                secrets,
                transcriptHash,
                Info,
                32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secrets);
        }
    }

    public static byte[] Respond(
        LocalEncryptionDevice recipient,
        ReadOnlySpan<byte> signedPreKeyPrivate,
        ReadOnlySpan<byte> oneTimePreKeyPrivate,
        ReadOnlySpan<byte> senderAgreementPublicKey,
        ReadOnlySpan<byte> senderEphemeralPublicKey,
        ReadOnlySpan<byte> transcriptHash)
    {
        ValidateContext(transcriptHash);

        var secrets = new byte[128];

        try
        {
            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    signedPreKeyPrivate,
                    senderAgreementPublicKey),
                secrets, 0);

            CopySecret(
                recipient.DeriveSharedSecret(
                    senderEphemeralPublicKey),
                secrets, 32);

            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    signedPreKeyPrivate,
                    senderEphemeralPublicKey),
                secrets, 64);

            CopySecret(
                X25519KeyAgreement.DeriveSharedSecret(
                    oneTimePreKeyPrivate,
                    senderEphemeralPublicKey),
                secrets, 96);

            return KeyDerivation.DeriveKey(
                secrets,
                transcriptHash,
                Info,
                32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secrets);
        }
    }

    private static void CopySecret(
        byte[] secret,
        byte[] destination,
        int offset)
    {
        try
        {
            if (secret.Length != 32)
                throw new CryptographicException(
                    "Invalid shared secret length.");

            secret.CopyTo(destination, offset);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static void ValidateContext(
        ReadOnlySpan<byte> transcriptHash)
    {
        if (transcriptHash.Length != 32)
            throw new CryptographicException(
                "Invalid transcript hash.");
    }
}
