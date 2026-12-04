using System.Runtime.Versioning;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Storage;

[SupportedOSPlatform("windows")]
public sealed class TransactionalSecureStorage(
    TransactionalCryptoStore store) : ISecureStorage
{
    public Task SaveAsync(
        string key,
        byte[] value,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        store.Execute(tx =>
        {
            tx.Save(key, value);
            return true;
        });

        return Task.CompletedTask;
    }

    public Task<byte[]?> LoadAsync(
        string key,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(
            store.Execute(tx => tx.Load(key)));
    }

    public Task<bool> ExistsAsync(
        string key,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(
            store.Execute(tx => tx.Exists(key)));
    }

    public Task DeleteAsync(
        string key,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        store.Execute(tx => tx.Delete(key));

        return Task.CompletedTask;
    }
}
