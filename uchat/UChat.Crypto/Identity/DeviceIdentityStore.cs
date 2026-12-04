using System.Security.Cryptography;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Identity;

public sealed class DeviceIdentityStore
{
    private const string StorageKey = "device-id.v1";

    private readonly ISecureStorage _storage;
    private readonly string _accountId;

    private static readonly SemaphoreSlim Gate =
        new(1, 1);

    public DeviceIdentityStore(
        ISecureStorage storage,
        string accountId)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);

        _storage = storage;
        _accountId = accountId;
    }

    public async Task<DeviceAddress> GetOrCreateAsync(
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);

        try
        {
            var existing = await _storage.LoadAsync(
                StorageKey,
                cancellationToken);

            if (existing is not null)
            {
                if (existing.Length != 16)
                {
                    throw new CryptographicException(
                        "Stored device identity is corrupted.");
                }

                var existingId = new Guid(existing);

                if (existingId == Guid.Empty)
                {
                    throw new CryptographicException(
                        "Stored device identity is invalid.");
                }

                return new DeviceAddress(
                    _accountId,
                    existingId);
            }

            var deviceId = Guid.NewGuid();

            await _storage.SaveAsync(
                StorageKey,
                deviceId.ToByteArray(),
                cancellationToken);

            return new DeviceAddress(
                _accountId,
                deviceId);
        }
        finally
        {
            Gate.Release();
        }
    }
}
