using System.Security.Cryptography;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Sessions;

public sealed class RatchetSessionStore(
    ISecureStorage storage)
{
    private static string GetStorageKey(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException(
                "Invalid session ID.");

        return $"ratchet-session.v1.{sessionId:N}";
    }

    public async Task SaveAsync(
        DoubleRatchetSession session,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var data = session.ExportState();

        try
        {
            await storage.SaveAsync(
                GetStorageKey(session.SessionId),
                data,
                ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public async Task<DoubleRatchetSession?> LoadAsync(
        Guid sessionId,
        CancellationToken ct = default)
    {
        var data = await storage.LoadAsync(
            GetStorageKey(sessionId), ct);

        if (data is null)
            return null;

        try
        {
            return DoubleRatchetSession.Restore(
                data, sessionId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public Task<bool> ExistsAsync(
        Guid sessionId,
        CancellationToken ct = default) =>
        storage.ExistsAsync(
            GetStorageKey(sessionId), ct);
}
