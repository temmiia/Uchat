using System.Security.Cryptography;

namespace UChat.Crypto.Primitives;

public static class KeyDerivation
{
    public static byte[] DeriveKey(
        ReadOnlySpan<byte> inputKeyMaterial,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> info,
        int outputLength = 32)
    {
        if (inputKeyMaterial.IsEmpty)
        {
            throw new ArgumentException(
                "Input key material cannot be empty.",
                nameof(inputKeyMaterial));
        }

        if (outputLength is < 1 or > 8160)
        {
            throw new ArgumentOutOfRangeException(
                nameof(outputLength));
        }

        var output = new byte[outputLength];

        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            inputKeyMaterial,
            output,
            salt,
            info);

        return output;
    }
}
