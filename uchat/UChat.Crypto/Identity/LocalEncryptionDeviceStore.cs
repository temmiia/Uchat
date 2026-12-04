using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Identity;

public sealed class LocalEncryptionDeviceStore(
    ISecureStorage storage,
    string accountId)
{
    private const string StorageKey =
        "local-encryption-device.v1";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly Ed25519IdentityKeyGenerator _generator = new();

    public async Task<LocalEncryptionDevice> GetOrCreateAsync(
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        byte[]? data = null;
        byte[]? identity = null;
        byte[]? agreement = null;

        try
        {
            data = await storage.LoadAsync(StorageKey, ct);

            Guid deviceId;

            if (data is null)
            {
                deviceId = Guid.NewGuid();

                identity = _generator.GenerateIdentity();

                agreement =
                    X25519KeyAgreement.GeneratePrivateKey();

                _generator.ValidateIdentity(identity);

                if (agreement.Length != 32)
                    throw new CryptographicException(
                        "Invalid agreement key.");

                data = new byte[21 + identity.Length + 32];

                data[0] = 1;

                deviceId.TryWriteBytes(data.AsSpan(1, 16));

                System.Buffers.Binary.BinaryPrimitives
                    .WriteInt32LittleEndian(
                        data.AsSpan(17, 4),
                        identity.Length);

                identity.CopyTo(data, 21);

                agreement.CopyTo(
                    data, 21 + identity.Length);

                await storage.SaveAsync(
                    StorageKey, data, ct);
            }
            else
            {
                if (data.Length < 54 || data[0] != 1)
                    throw new CryptographicException(
                        "Invalid local device record.");

                deviceId = new Guid(data.AsSpan(1, 16));

                var identityLength =
                    System.Buffers.Binary.BinaryPrimitives
                        .ReadInt32LittleEndian(
                            data.AsSpan(17, 4));

                if (deviceId == Guid.Empty ||
                    identityLength <= 0 ||
                    identityLength != data.Length - 53)
                {
                    throw new CryptographicException(
                        "Corrupted local device record.");
                }

                identity = data.AsSpan(
                    21, identityLength).ToArray();

                agreement = data.AsSpan(
                    21 + identityLength, 32).ToArray();

                _generator.ValidateIdentity(identity);

                _ = X25519KeyAgreement.GetPublicKey(
                    agreement);
            }

            var result = new LocalEncryptionDevice(
                new DeviceAddress(accountId, deviceId),
                identity,
                agreement);

            identity = null;
            agreement = null;

            return result;
        }
        finally
        {
            if (data is not null)
                CryptographicOperations.ZeroMemory(data);

            if (identity is not null)
                CryptographicOperations.ZeroMemory(identity);

            if (agreement is not null)
                CryptographicOperations.ZeroMemory(agreement);

            Gate.Release();
        }
    }
}
