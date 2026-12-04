using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;

namespace UChat.Crypto.Primitives;

public static class X25519KeyAgreement
{
    public const int PrivateKeySize = 32;
    public const int PublicKeySize = 32;
    public const int SharedSecretSize = 32;

    public static byte[] GeneratePrivateKey()
    {
        return RandomNumberGenerator.GetBytes(
            PrivateKeySize);
    }

    public static byte[] GetPublicKey(
        ReadOnlySpan<byte> privateKey)
    {
        ValidatePrivateKey(privateKey);

        var keyBytes = privateKey.ToArray();

        try
        {
            var key = new X25519PrivateKeyParameters(
                keyBytes, 0);

            return key.GeneratePublicKey().GetEncoded();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    public static byte[] DeriveSharedSecret(
        ReadOnlySpan<byte> privateKey,
        ReadOnlySpan<byte> remotePublicKey)
    {
        ValidatePrivateKey(privateKey);

        if (remotePublicKey.Length != PublicKeySize)
        {
            throw new CryptographicException(
                "Invalid X25519 public key length.");
        }

        var keyBytes = privateKey.ToArray();

        var secret = new byte[SharedSecretSize];

        try
        {
            var local = new X25519PrivateKeyParameters(
                keyBytes, 0);

            var remote = new X25519PublicKeyParameters(
                remotePublicKey.ToArray(), 0);

            local.GenerateSecret(remote, secret, 0);

            Span<byte> zero = stackalloc byte[
                SharedSecretSize];

            zero.Clear();

            if (CryptographicOperations.FixedTimeEquals(
                secret, zero))
            {
                throw new CryptographicException(
                    "Invalid X25519 shared secret.");
            }

            return secret;
        }
        catch (InvalidOperationException ex)
        {
            CryptographicOperations.ZeroMemory(secret);

            throw new CryptographicException(
                "X25519 key agreement failed.", ex);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(secret);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private static void ValidatePrivateKey(
        ReadOnlySpan<byte> privateKey)
    {
        if (privateKey.Length != PrivateKeySize)
        {
            throw new CryptographicException(
                "Invalid X25519 private key length.");
        }
    }
}
