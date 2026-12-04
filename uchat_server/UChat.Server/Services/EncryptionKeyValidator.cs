using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace UChat.Server.Services;

public static class EncryptionKeyValidator
{
    public static bool IsCanonicalBase64(
        string? value,
        int expectedBytes)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var expectedLength =
            ((expectedBytes + 2) / 3) * 4;

        if (value.Length != expectedLength)
            return false;

        var buffer = new byte[expectedBytes];

        if (!Convert.TryFromBase64String(
            value, buffer, out var written))
        {
            return false;
        }

        return written == expectedBytes &&
            Convert.ToBase64String(buffer) == value;
    }

    public static bool VerifySignature(
        string? identityPublicKey,
        ReadOnlySpan<byte> payload,
        string? signature)
    {
        if (!IsCanonicalBase64(identityPublicKey, 32) ||
            !IsCanonicalBase64(signature, 64))
        {
            return false;
        }

        try
        {
            var key = new Ed25519PublicKeyParameters(
                Convert.FromBase64String(identityPublicKey!), 0);

            var verifier = new Ed25519Signer();

            verifier.Init(false, key);

            var bytes = payload.ToArray();

            verifier.BlockUpdate(
                bytes, 0, bytes.Length);

            return verifier.VerifySignature(
                Convert.FromBase64String(signature!));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
