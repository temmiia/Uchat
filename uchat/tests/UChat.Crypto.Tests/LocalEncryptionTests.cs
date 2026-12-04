using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Identity;
using UChat.Crypto.PreKeys;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Tests;

public sealed class LocalEncryptionTests
{
    private static CancellationToken Ct =>
        TestContext.Current.CancellationToken;

    private sealed class MemoryStorage : ISecureStorage
    {
        private readonly Dictionary<string, byte[]> _data = new();

        public Task SaveAsync(
            string key,
            byte[] value,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            _data[key] = value.ToArray();

            return Task.CompletedTask;
        }

        public Task<byte[]?> LoadAsync(
            string key,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            return Task.FromResult(
                _data.TryGetValue(key, out var value)
                    ? value.ToArray()
                    : null);
        }

        public Task<bool> ExistsAsync(
            string key,
            CancellationToken ct = default) =>
            Task.FromResult(_data.ContainsKey(key));

        public Task DeleteAsync(
            string key,
            CancellationToken ct = default)
        {
            if (_data.Remove(key, out var value))
                CryptographicOperations.ZeroMemory(value);

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Device_PersistsIdentityAcrossRestarts()
    {
        var storage = new MemoryStorage();

        using var first =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        using var second =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        Assert.Equal(first.Address, second.Address);

        Assert.Equal(
            first.CreateRegistration("PC"),
            second.CreateRegistration("PC"));
    }

    [Fact]
    public async Task Device_RegistrationSignature_IsValid()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var request = device.CreateRegistration("PC");

        var identity = Convert.FromBase64String(
            request.IdentityPublicKey);

        var agreement = Convert.FromBase64String(
            request.AgreementPublicKey);

        var payload = KeySignaturePayload.ForDeviceAgreement(
            "alice", request.DeviceId, identity, agreement);

        Assert.True(new Ed25519IdentityKeyGenerator().Verify(
            identity,
            payload,
            Convert.FromBase64String(
                request.AgreementSignature)));
    }

    [Fact]
    public async Task Device_CorruptedRecord_IsRejected()
    {
        var storage = new MemoryStorage();

        await storage.SaveAsync(
            "local-encryption-device.v1",
            new byte[85], Ct);

        var store = new LocalEncryptionDeviceStore(
            storage, "alice");

        await Assert.ThrowsAsync<CryptographicException>(
            () => store.GetOrCreateAsync(Ct));
    }

    [Fact]
    public async Task Device_DisposedInstance_CannotSign()
    {
        var storage = new MemoryStorage();

        var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        device.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => device.Sign(new byte[32]));
    }

    [Fact]
    public async Task PreKey_PrivateKeyMatchesPublishedKey()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var store = new LocalPreKeyStore(storage, device);

        var published = await store.CreateAsync(true, Ct);

        var privateKey = await store.LoadPrivateKeyAsync(
            published.KeyId, Ct);

        try
        {
            Assert.Equal(
                published.PublicKey,
                Convert.ToBase64String(
                    X25519KeyAgreement.GetPublicKey(
                        privateKey)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    [Fact]
    public async Task PreKey_BatchContainsUniqueKeys()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var store = new LocalPreKeyStore(storage, device);

        var keys = await store.CreateBatchAsync(50, true, Ct);

        Assert.Equal(50, keys.Length);

        Assert.Equal(50, keys.Select(
            x => x.KeyId).Distinct().Count());

        Assert.Equal(50, keys.Select(
            x => x.PublicKey).Distinct().Count());

        Assert.All(keys, x => Assert.True(x.IsOneTime));
    }

    [Fact]
    public async Task PreKey_MissingPrivateKey_IsRejected()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var store = new LocalPreKeyStore(storage, device);

        await Assert.ThrowsAsync<CryptographicException>(
            () => store.LoadPrivateKeyAsync(
                Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task PublicationJournal_PersistsAcrossRestarts()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var keys = await new LocalPreKeyStore(
            storage, device).CreateBatchAsync(5, true, Ct);

        await new PreKeyPublicationStore(
            storage, device).SaveAsync(keys, Ct);

        var restored = await new PreKeyPublicationStore(
            storage, device).LoadAsync(Ct);

        Assert.Equal(keys, restored);
    }

    [Fact]
    public async Task PublicationJournal_ClearRemovesPendingBatch()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var keys = await new LocalPreKeyStore(
            storage, device).CreateBatchAsync(5, true, Ct);

        var journal = new PreKeyPublicationStore(
            storage, device);

        await journal.SaveAsync(keys, Ct);

        await journal.ClearAsync(Ct);

        Assert.Empty(await journal.LoadAsync(Ct));

        // Clearing the journal must not delete private keys.
        var privateKey = await new LocalPreKeyStore(
            storage, device).LoadPrivateKeyAsync(
                keys[0].KeyId, Ct);

        try
        {
            Assert.Equal(32, privateKey.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    [Fact]
    public async Task Bundle_ValidSignaturesAccepted_TamperingRejected()
    {
        var storage = new MemoryStorage();

        using var device =
            await new LocalEncryptionDeviceStore(
                storage, "alice").GetOrCreateAsync(Ct);

        var registration = device.CreateRegistration("PC");

        var store = new LocalPreKeyStore(storage, device);

        var signed = await store.CreateAsync(false, Ct);
        var oneTime = await store.CreateAsync(true, Ct);

        static PreKeyResponse Map(PublishPreKeyRequest key) =>
            new(
                key.KeyId,
                key.PublicKey,
                key.Signature,
                key.IsOneTime,
                key.ExpiresAtUtc);

        var bundle = new PreKeyBundleResponse(
            new EncryptionDeviceResponse(
                "alice",
                registration.DeviceId,
                registration.DeviceName,
                registration.IdentityPublicKey,
                registration.AgreementPublicKey,
                registration.AgreementSignature,
                registration.ProtocolVersion,
                DateTime.UtcNow),
            Map(signed),
            Map(oneTime));

        PreKeyBundleValidator.Validate(
            bundle, device.Address, DateTime.UtcNow);

        var modified = bundle with
        {
            SignedPreKey = bundle.SignedPreKey with
            {
                ExpiresAtUtc =
                    signed.ExpiresAtUtc.AddDays(1)
            }
        };

        Assert.Throws<CryptographicException>(
            () => PreKeyBundleValidator.Validate(
                modified, device.Address, DateTime.UtcNow));
    }
}
