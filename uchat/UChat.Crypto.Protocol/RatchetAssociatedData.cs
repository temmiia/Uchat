using System.Security.Cryptography;
using System.Text;

namespace UChat.Crypto.Protocol;

public static class RatchetAssociatedData
{
    public static byte[] Encode(
        RatchetHeader header,
        Guid messageId,
        ReadOnlySpan<byte> transcriptHash)
    {
        ArgumentNullException.ThrowIfNull(header);

        if (header.SessionId == Guid.Empty ||
            messageId == Guid.Empty ||
            header.ProtocolVersion !=
                KeySignaturePayload.ProtocolVersion ||
            transcriptHash.Length != 32)
        {
            throw new CryptographicException(
                "Invalid ratchet header.");
        }

        if (string.IsNullOrWhiteSpace(
                header.RatchetPublicKey) ||
            header.RatchetPublicKey.Length != 44)
        {
            throw new CryptographicException(
                "Invalid ratchet public key.");
        }

        var publicKey = new byte[32];

        if (!Convert.TryFromBase64String(
                header.RatchetPublicKey,
                publicKey,
                out var written) ||
            written != 32 ||
            Convert.ToBase64String(publicKey) !=
                header.RatchetPublicKey)
        {
            throw new CryptographicException(
                "Invalid ratchet public key encoding.");
        }

        using var stream = new MemoryStream();

        using var writer = new BinaryWriter(
            stream, Encoding.UTF8, leaveOpen: true);

        writer.Write("UChat.RatchetMessage.v1");
        writer.Write(header.ProtocolVersion);
        writer.Write(header.SessionId.ToString("N"));
        writer.Write(messageId.ToString("N"));
        writer.Write(publicKey);
        writer.Write(header.PreviousChainLength);
        writer.Write(header.MessageNumber);
        writer.Write(transcriptHash);

        writer.Flush();

        return stream.ToArray();
    }
}
