using System.Collections.Concurrent;
using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Identity;

namespace UChat.Crypto.Tests;

public sealed class IdentityKeyStoreTests
{
    private sealed class MemoryStorage : ISecureStorage
    {
        private readonly ConcurrentDictionary<string, byte[]>
            _values = new();

        public Task SaveAsync(
            string key,
            byte[] value,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _values[key] = value.ToArray();

            return Task.CompletedTask;
        }

        public Task<byte[]?> LoadAsync(
            string key,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult<byte[]?>(
                _values.TryGetValue(key, out var value)
                    ? value.ToArray()
                    : null);
        }

        public Task<bool> ExistsAsync(
            string key,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                _values.ContainsKey(key));
        }

        public Task DeleteAsync(
            string key,
            CancellationToken cancellationToken = default)
        {
            _values.TryRemove(key, out _);

            return Task.CompletedTask;
        }
    }

    // Test double only. Not a real cryptographic identity.
    private sealed class TestGenerator
        : IIdentityKeyGenerator
    {
        public string AlgorithmId => "test-only";

        public int GenerationCount { get; private set; }

        public byte[] GenerateIdentity()
        {
            GenerationCount++;

            return RandomNumberGenerator.GetBytes(32);
        }

        public byte[] ExportPublicKey(
            ReadOnlySpan<byte> identity)
        {
            return SHA256.HashData(identity);
        }

        public void ValidateIdentity(
            ReadOnlySpan<byte> identity)
        {
            if (identity.Length != 32)
            {
                throw new CryptographicException(
                    "Invalid test identity.");
            }
        }
    }

    private static IdentityKeyStore CreateStore(
        MemoryStorage storage,
        TestGenerator generator)
    {
        return new IdentityKeyStore(
            storage,
            new DeviceIdentityStore(storage, "alice"),
            generator);
    }

    [Fact]
    public async Task FirstCall_CreatesIdentity()
    {
        var storage = new MemoryStorage();
        var generator = new TestGenerator();

        var store = CreateStore(storage, generator);

        var identity = await store.GetOrCreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("alice", identity.Address.AccountId);
        Assert.NotEqual(Guid.Empty, identity.Address.DeviceId);
        Assert.Equal("test-only", identity.AlgorithmId);
        Assert.NotEmpty(identity.PublicKey);
        Assert.Equal(1, generator.GenerationCount);

        Assert.True(
            await storage.ExistsAsync("identity-key.v1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RepeatedCalls_ReuseIdentity()
    {
        var storage = new MemoryStorage();
        var generator = new TestGenerator();

        var store = CreateStore(storage, generator);

        var first = await store.GetOrCreateAsync(TestContext.Current.CancellationToken);
        var second = await store.GetOrCreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
        Assert.Equal(1, generator.GenerationCount);
    }

    [Fact]
    public async Task NewStoreInstance_ReusesIdentity()
    {
        var storage = new MemoryStorage();

        var firstGenerator = new TestGenerator();
        var secondGenerator = new TestGenerator();

        var first = await CreateStore(
            storage,
            firstGenerator).GetOrCreateAsync(TestContext.Current.CancellationToken);

        var second = await CreateStore(
            storage,
            secondGenerator).GetOrCreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
        Assert.Equal(0, secondGenerator.GenerationCount);
    }

    [Fact]
    public async Task ConcurrentCalls_CreateOnlyOneIdentity()
    {
        var storage = new MemoryStorage();
        var generator = new TestGenerator();

        var store = CreateStore(storage, generator);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 20)
                .Select(_ => store.GetOrCreateAsync()));

        Assert.All(
            results,
            result => Assert.Equal(results[0], result));

        Assert.Equal(1, generator.GenerationCount);
    }

    [Fact]
    public async Task CorruptedIdentity_IsNotReplaced()
    {
        var storage = new MemoryStorage();
        var generator = new TestGenerator();

        await storage.SaveAsync("identity-key.v1", [1, 2, 3], TestContext.Current.CancellationToken);

        var store = CreateStore(storage, generator);

        await Assert.ThrowsAsync<CryptographicException>(
            () => store.GetOrCreateAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0, generator.GenerationCount);

        Assert.Equal(
            new byte[] { 1, 2, 3 },
            await storage.LoadAsync("identity-key.v1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PublicIdentity_DoesNotExposePrivateBytes()
    {
        var storage = new MemoryStorage();
        var generator = new TestGenerator();

        var store = CreateStore(storage, generator);

        var identity = await store.GetOrCreateAsync(TestContext.Current.CancellationToken);

        var privateBytes = await storage.LoadAsync("identity-key.v1", TestContext.Current.CancellationToken);

        Assert.NotNull(privateBytes);

        Assert.NotEqual(
            Convert.ToBase64String(privateBytes),
            identity.PublicKey);
    }
}
