using System.Security.Cryptography;

namespace UChat.Crypto.Sessions;

public static class ChainKeyRatchet
{
    public static (
        byte[] NextChainKey,
        byte[] MessageKey) Advance(
            ReadOnlySpan<byte> chainKey)
    {
        if (chainKey.Length != 32)
            throw new CryptographicException(
                "Invalid chain key.");

        var messageKey = HMACSHA256.HashData(
            chainKey, new byte[] { 1 });

        try
        {
            var nextChainKey = HMACSHA256.HashData(
                chainKey, new byte[] { 2 });

            return (nextChainKey, messageKey);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(messageKey);
            throw;
        }
    }
}
