using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Identity;

public enum IdentityTrustStatus
{
    Unknown,
    Trusted,
    Changed
}

public sealed class TrustedIdentityStore(
    ISecureStorage storage)
{
    private static readonly SemaphoreSlim Gate =
        new(1, 1);

    public async Task<IdentityTrustStatus> CheckAsync(
        DeviceAddress address,
        string publicKey,
        CancellationToken ct = default)
    {
        var candidate = Decode(publicKey);

        var existing = await storage.LoadAsync(
            GetStorageKey(address), ct);

        if (existing is null)
            return IdentityTrustStatus.Unknown;

        if (existing.Length != 32)
            throw new CryptographicException(
                "Corrupted trusted identity.");

        return CryptographicOperations.FixedTimeEquals(
            existing, candidate)
                ? IdentityTrustStatus.Trusted
                : IdentityTrustStatus.Changed;
    }

    public async Task TrustAsync(
        DeviceAddress address,
        string publicKey,
        CancellationToken ct = default)
    {
        var candidate = Decode(publicKey);

        await Gate.WaitAsync(ct);

        try
        {
            var key = GetStorageKey(address);

            var existing = await storage.LoadAsync(
                key, ct);

            if (existing is not null)
            {
                if (existing.Length != 32 ||
                    !CryptographicOperations.FixedTimeEquals(
                        existing, candidate))
                {
                    throw new CryptographicException(
                        "Identity key replacement is forbidden.");
                }

                return;
            }

            await storage.SaveAsync(
                key, candidate, ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<string> RequireTrustedAsync(
        DeviceAddress address,
        CancellationToken ct = default)
    {
        var existing = await storage.LoadAsync(
            GetStorageKey(address), ct);

        if (existing is null ||
            existing.Length != 32)
        {
            throw new CryptographicException(
                "Device identity is not trusted.");
        }

        return Convert.ToBase64String(existing);
    }

    private static string GetStorageKey(
        DeviceAddress address)
    {
        var accountHash = Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    address.AccountId)));

        return
            $"trusted-identity.v1.{accountHash}.{address.DeviceId:N}";
    }

    private static byte[] Decode(string value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length != 44)
        {
            throw new CryptographicException(
                "Invalid identity key.");
        }

        var bytes = new byte[32];

        if (!Convert.TryFromBase64String(
                value, bytes, out var written) ||
            written != 32 ||
            Convert.ToBase64String(bytes) != value)
        {
            throw new CryptographicException(
                "Invalid identity key encoding.");
        }

        return bytes;
    }
}
