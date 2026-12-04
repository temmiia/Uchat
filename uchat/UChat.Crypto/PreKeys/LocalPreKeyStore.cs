using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.PreKeys;

public sealed class LocalPreKeyStore(
    ISecureStorage storage,
    LocalEncryptionDevice device)
{
    public async Task<PublishPreKeyRequest> CreateAsync(
        bool isOneTime,
        CancellationToken ct = default)
    {
        var keyId = Guid.NewGuid();

        var expiresAtUtc =
            DateTime.UtcNow.AddDays(isOneTime ? 14 : 7);

        var privateKey =
            X25519KeyAgreement.GeneratePrivateKey();

        try
        {
            var publicKey =
                X25519KeyAgreement.GetPublicKey(privateKey);

            var payload = KeySignaturePayload.ForPreKey(
                device.Address.AccountId,
                device.Address.DeviceId,
                keyId,
                publicKey,
                isOneTime,
                expiresAtUtc);

            var signature = device.Sign(payload);

            var request = new PublishPreKeyRequest(
                keyId,
                Convert.ToBase64String(publicKey),
                Convert.ToBase64String(signature),
                isOneTime,
                expiresAtUtc);

            await storage.SaveAsync(
                GetStorageKey(keyId),
                privateKey,
                ct);

            return request;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    public async Task<PublishPreKeyRequest[]> CreateBatchAsync(
        int count,
        bool isOneTime,
        CancellationToken ct = default)
    {
        if (count is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(count));

        var result = new PublishPreKeyRequest[count];

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();

            result[i] = await CreateAsync(
                isOneTime, ct);
        }

        return result;
    }

    public async Task<byte[]> LoadPrivateKeyAsync(
        Guid keyId,
        CancellationToken ct = default)
    {
        var key = await storage.LoadAsync(
            GetStorageKey(keyId), ct);

        if (key is null)
            throw new CryptographicException(
                "Local PreKey is missing.");

        if (key.Length != 32)
        {
            CryptographicOperations.ZeroMemory(key);

            throw new CryptographicException(
                "Invalid local PreKey.");
        }

        return key;
    }

    private string GetStorageKey(Guid keyId)
    {
        if (keyId == Guid.Empty)
            throw new ArgumentException("Invalid PreKey ID.");

        return $"prekey.v1.{device.Address.DeviceId:N}.{keyId:N}";
    }
}
