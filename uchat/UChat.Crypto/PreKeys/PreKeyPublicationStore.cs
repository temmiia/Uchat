using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.PreKeys;

public sealed class PreKeyPublicationStore(
    ISecureStorage storage,
    LocalEncryptionDevice device)
{
    private string StorageKey =>
        $"prekey-publication.v1.{device.Address.DeviceId:N}";

    public async Task<PublishPreKeyRequest[]> LoadAsync(
        CancellationToken ct = default)
    {
        var data = await storage.LoadAsync(StorageKey, ct);

        if (data is null)
            return [];

        try
        {
            return JsonSerializer
                .Deserialize<PublishPreKeyRequest[]>(data)
                ?? throw new CryptographicException(
                    "Invalid publication journal.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public async Task SaveAsync(
        PublishPreKeyRequest[] keys,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);

        if (keys.Length is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(keys));

        var data = JsonSerializer.SerializeToUtf8Bytes(keys);

        try
        {
            await storage.SaveAsync(StorageKey, data, ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public Task ClearAsync(
        CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKey, ct);
}
