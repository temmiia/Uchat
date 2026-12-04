using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Sessions;

public sealed class DirectionalRatchets : IDisposable
{
    public SymmetricRatchet Sending { get; }

    public SymmetricRatchet Receiving { get; }

    public DirectionalRatchets(
        ReadOnlySpan<byte> rootKey,
        ReadOnlySpan<byte> transcriptHash,
        bool isInitiator)
    {
        if (rootKey.Length != 32 ||
            transcriptHash.Length != 32)
        {
            throw new CryptographicException(
                "Invalid ratchet initialization.");
        }

        var material = KeyDerivation.DeriveKey(
            rootKey,
            transcriptHash,
            Encoding.UTF8.GetBytes(
                "UChat.DirectionalChains.v1"),
            64);

        try
        {
            var first = material.AsSpan(0, 32);
            var second = material.AsSpan(32, 32);

            Sending = new SymmetricRatchet(
                isInitiator ? first : second);

            Receiving = new SymmetricRatchet(
                isInitiator ? second : first);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                material);
        }
    }

    public void Dispose()
    {
        Sending.Dispose();
        Receiving.Dispose();
    }
}
