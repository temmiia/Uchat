using System.Security.Cryptography;
using System.Text;

namespace UChat.Crypto.Protocol;

public static class HandshakeTranscript
{
    public static byte[] ComputeHash(
        Guid sessionId,
        EncryptionDeviceResponse sender,
        PreKeyBundleResponse recipient,
        ReadOnlySpan<byte> ephemeralPublicKey)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipient);

        if (sessionId == Guid.Empty)
            throw new ArgumentException(
                "Invalid session ID.");

        if (ephemeralPublicKey.Length != 32)
            throw new ArgumentException(
                "Invalid ephemeral public key.");

        if (recipient.OneTimePreKey is null)
            throw new CryptographicException(
                "One-time PreKey is required.");

        using var stream = new MemoryStream();

        using var writer = new BinaryWriter(
            stream, Encoding.UTF8, leaveOpen: true);

        writer.Write("UChat.HandshakeTranscript.v1");

        writer.Write(KeySignaturePayload.ProtocolVersion);

        writer.Write(sessionId.ToString("N"));

        WriteDevice(writer, sender);

        WriteDevice(writer, recipient.Device);

        WritePreKey(writer, recipient.SignedPreKey);

        WritePreKey(writer, recipient.OneTimePreKey);

        writer.Write(ephemeralPublicKey);

        writer.Flush();

        return SHA256.HashData(stream.ToArray());
    }

    private static void WriteDevice(
        BinaryWriter writer,
        EncryptionDeviceResponse device)
    {
        writer.Write(device.AccountId);

        writer.Write(device.DeviceId.ToString("N"));

        writer.Write(device.ProtocolVersion);

        writer.Write(device.IdentityPublicKey);

        writer.Write(device.AgreementPublicKey);

        writer.Write(device.AgreementSignature);
    }

    private static void WritePreKey(
        BinaryWriter writer,
        PreKeyResponse key)
    {
        writer.Write(key.KeyId.ToString("N"));

        writer.Write(key.PublicKey);

        writer.Write(key.Signature);

        writer.Write(key.IsOneTime);

        writer.Write(key.ExpiresAtUtc.Ticks);
    }
}
