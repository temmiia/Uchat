using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Sessions;

public sealed class PersistentRatchetService
{
    private static readonly SemaphoreSlim Gate =
        new(1, 1);

    private readonly RatchetSessionStore _store;

    public PersistentRatchetService(
        ISecureStorage storage)
    {
        _store = new RatchetSessionStore(storage);
    }

    public async Task CreateAsync(
        DoubleRatchetSession session,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        try
        {
            if (await _store.ExistsAsync(
                    session.SessionId, ct))
            {
                throw new CryptographicException(
                    "Session already exists.");
            }

            await _store.SaveAsync(session, ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<EncryptedMessageEnvelope> EncryptAsync(
        Guid sessionId,
        byte[] plaintext,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        await Gate.WaitAsync(ct);

        try
        {
            using var session =
                await _store.LoadAsync(sessionId, ct)
                ?? throw new CryptographicException(
                    "Encryption session not found.");

            var envelope = session.Encrypt(plaintext);

            ct.ThrowIfCancellationRequested();

            await _store.SaveAsync(
                session, CancellationToken.None);

            return envelope;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<byte[]> DecryptAsync(
        Guid sessionId,
        EncryptedMessageEnvelope envelope,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        byte[]? plaintext = null;

        try
        {
            using var session =
                await _store.LoadAsync(sessionId, ct)
                ?? throw new CryptographicException(
                    "Decryption session not found.");

            plaintext = session.Decrypt(envelope);

            ct.ThrowIfCancellationRequested();

            await _store.SaveAsync(
                session, CancellationToken.None);

            var result = plaintext;

            plaintext = null;

            return result;
        }
        finally
        {
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(
                    plaintext);

            Gate.Release();
        }
    }
}
