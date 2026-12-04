using System.Security.Cryptography;

namespace UChat.Crypto.Sessions;

public sealed class SymmetricRatchet : IDisposable
{
    private readonly object _gate = new();

    private byte[] _chainKey;

    private bool _disposed;

    private ulong _messageNumber;

    public SymmetricRatchet(
        ReadOnlySpan<byte> chainKey,
        ulong messageNumber = 0)
    {
        if (chainKey.Length != 32)
            throw new CryptographicException(
                "Invalid chain key.");

        _chainKey = chainKey.ToArray();
        _messageNumber = messageNumber;
    }

    public (ulong MessageNumber, byte[] MessageKey)
        NextMessageKey()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(
                _disposed, this);

            if (_messageNumber == ulong.MaxValue)
                throw new CryptographicException(
                    "Message counter exhausted.");

            var messageKey = HMACSHA256.HashData(
                _chainKey, new byte[] { 1 });

            byte[] nextChainKey;

            try
            {
                nextChainKey = HMACSHA256.HashData(
                    _chainKey, new byte[] { 2 });
            }
            catch
            {
                CryptographicOperations.ZeroMemory(
                    messageKey);

                throw;
            }

            CryptographicOperations.ZeroMemory(
                _chainKey);

            _chainKey = nextChainKey;

            var number = _messageNumber++;

            return (number, messageKey);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;

            CryptographicOperations.ZeroMemory(
                _chainKey);
        }
    }
}
