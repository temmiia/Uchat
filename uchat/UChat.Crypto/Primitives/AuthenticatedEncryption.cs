using System.Security.Cryptography;

namespace UChat.Crypto.Primitives;

public static class AuthenticatedEncryption
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static byte[] Encrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);

        var result = new byte[
            NonceSize + TagSize + plaintext.Length];

        var nonce = result.AsSpan(0, NonceSize);

        var tag = result.AsSpan(
            NonceSize, TagSize);

        var ciphertext = result.AsSpan(
            NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(key, TagSize);

        aes.Encrypt(
            nonce,
            plaintext,
            ciphertext,
            tag,
            associatedData);

        return result;
    }

    public static byte[] Decrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> encrypted,
        ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);

        if (encrypted.Length < NonceSize + TagSize)
        {
            throw new CryptographicException(
                "Invalid encrypted payload.");
        }

        var nonce = encrypted[..NonceSize];

        var tag = encrypted.Slice(
            NonceSize, TagSize);

        var ciphertext = encrypted[
            (NonceSize + TagSize)..];

        var plaintext = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);

            aes.Decrypt(
                nonce,
                ciphertext,
                tag,
                plaintext,
                associatedData);

            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(
                plaintext);

            throw;
        }
    }

    private static void ValidateKey(
        ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new CryptographicException(
                "AES-256 requires a 32-byte key.");
        }
    }
}
