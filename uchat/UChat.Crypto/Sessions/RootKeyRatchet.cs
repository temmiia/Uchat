using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Sessions;

public static class RootKeyRatchet
{
    private static readonly byte[] Info =
        Encoding.UTF8.GetBytes("UChat.RootRatchet.v1");

    public static (byte[] RootKey, byte[] ChainKey) Advance(
        ReadOnlySpan<byte> rootKey,
        ReadOnlySpan<byte> localPrivateKey,
        ReadOnlySpan<byte> remotePublicKey)
    {
        if (rootKey.Length != 32)
            throw new CryptographicException(
                "Invalid root key.");

        var secret = X25519KeyAgreement.DeriveSharedSecret(
            localPrivateKey,
            remotePublicKey);

        byte[]? material = null;

        try
        {
            material = KeyDerivation.DeriveKey(
                secret,
                rootKey,
                Info,
                64);

            return (
                material.AsSpan(0, 32).ToArray(),
                material.AsSpan(32, 32).ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);

            if (material is not null)
                CryptographicOperations.ZeroMemory(material);
        }
    }
}
