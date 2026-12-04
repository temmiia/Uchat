using System.Security.Cryptography;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Identity;

public sealed class IdentityKeyStore
{
    private readonly ISecureStorage _storage;
    private readonly DeviceIdentityStore _deviceStore;
    private readonly IIdentityKeyGenerator _generator;

    private static readonly SemaphoreSlim Gate =
        new(1, 1);

    private const string StorageKey =
        "identity-key.v1";

    public IdentityKeyStore(
        ISecureStorage storage,
        DeviceIdentityStore deviceStore,
        IIdentityKeyGenerator generator)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(deviceStore);
        ArgumentNullException.ThrowIfNull(generator);

        _storage = storage;
        _deviceStore = deviceStore;
        _generator = generator;
    }

    public async Task<PublicDeviceIdentity>
        GetOrCreateAsync(
            CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);

        byte[]? identity = null;

        try
        {
            var address = await _deviceStore
                .GetOrCreateAsync(cancellationToken);

            identity = await _storage.LoadAsync(
                StorageKey,
                cancellationToken);

            var isNew = identity is null;

            identity ??= _generator.GenerateIdentity();

            _generator.ValidateIdentity(identity);

            var publicKey =
                _generator.ExportPublicKey(identity);

            if (publicKey.Length == 0)
            {
                throw new CryptographicException(
                    "Identity public key is empty.");
            }

            if (isNew)
            {
                await _storage.SaveAsync(
                    StorageKey,
                    identity,
                    cancellationToken);
            }

            return new PublicDeviceIdentity(
                address,
                _generator.AlgorithmId,
                Convert.ToBase64String(publicKey));
        }
        finally
        {
            if (identity is not null)
            {
                CryptographicOperations.ZeroMemory(
                    identity);
            }

            Gate.Release();
        }
    }
}
