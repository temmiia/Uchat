using System.Security.Cryptography;
using System.Runtime.Versioning;
using UChat.Crypto.Identity;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Tests;

[SupportedOSPlatform("windows")]
public sealed class WindowsSecureStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "UChat.Crypto.Tests",
        Guid.NewGuid().ToString("N"));

    private WindowsSecureStorage CreateStorage(
        string accountId = "alice",
        string serverId = "test-server")
    {
        return new WindowsSecureStorage(
            accountId,
            serverId,
            _root);
    }

    [Fact]
    public async Task SaveAndLoad_RoundTrip()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        var original = RandomNumberGenerator.GetBytes(64);

        await storage.SaveAsync("private-key", original, TestContext.Current.CancellationToken);

        var restored = await storage.LoadAsync("private-key", TestContext.Current.CancellationToken);

        Assert.Equal(original, restored);
    }

    [Fact]
    public async Task MissingKey_ReturnsNull()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        Assert.Null(await storage.LoadAsync("missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StoredData_IsNotPlaintext()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        var original = RandomNumberGenerator.GetBytes(64);

        await storage.SaveAsync("secret", original, TestContext.Current.CancellationToken);

        var file = Assert.Single(
            Directory.GetFiles(
                _root,
                "*.bin",
                SearchOption.AllDirectories));

        var stored = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);

        Assert.False(original.SequenceEqual(stored));
    }

    [Fact]
    public async Task Accounts_AreIsolated()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var alice = CreateStorage("alice");
        var bob = CreateStorage("bob");

        await alice.SaveAsync("secret", [1, 2, 3], TestContext.Current.CancellationToken);

        Assert.Null(await bob.LoadAsync("secret", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Servers_AreIsolated()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var first = CreateStorage("alice", "server-a");
        var second = CreateStorage("alice", "server-b");

        await first.SaveAsync("secret", [1, 2, 3], TestContext.Current.CancellationToken);

        Assert.Null(await second.LoadAsync("secret", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Overwrite_ReplacesPreviousValue()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        await storage.SaveAsync("secret", [1, 2, 3], TestContext.Current.CancellationToken);
        await storage.SaveAsync("secret", [4, 5, 6], TestContext.Current.CancellationToken);

        Assert.Equal(
            new byte[] { 4, 5, 6 },
            await storage.LoadAsync("secret", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delete_RemovesStoredValue()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        await storage.SaveAsync("secret", [1, 2, 3], TestContext.Current.CancellationToken);

        Assert.True(await storage.ExistsAsync("secret", TestContext.Current.CancellationToken));

        await storage.DeleteAsync("secret", TestContext.Current.CancellationToken);

        Assert.False(await storage.ExistsAsync("secret", TestContext.Current.CancellationToken));

        Assert.Null(await storage.LoadAsync("secret", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CorruptedData_Throws()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var storage = CreateStorage();

        await storage.SaveAsync("secret", [1, 2, 3], TestContext.Current.CancellationToken);

        var file = Assert.Single(
            Directory.GetFiles(
                _root,
                "*.bin",
                SearchOption.AllDirectories));

        await File.WriteAllBytesAsync(file, RandomNumberGenerator.GetBytes(32), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<CryptographicException>(
            () => storage.LoadAsync("secret", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeviceIdentity_PersistsAcrossInstances()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var first = new DeviceIdentityStore(
            CreateStorage(),
            "alice");

        var second = new DeviceIdentityStore(
            CreateStorage(),
            "alice");

        var firstAddress = await first.GetOrCreateAsync(TestContext.Current.CancellationToken);
        var secondAddress = await second.GetOrCreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(firstAddress, secondAddress);
        Assert.NotEqual(Guid.Empty, firstAddress.DeviceId);
    }

    [Fact]
    public async Task ConcurrentCalls_ReturnSameDeviceIdentity()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var store = new DeviceIdentityStore(
            CreateStorage(),
            "alice");

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => store.GetOrCreateAsync());

        var addresses = await Task.WhenAll(tasks);

        Assert.All(
            addresses,
            address => Assert.Equal(addresses[0], address));
    }

    [Fact]
    public async Task DifferentAccounts_HaveDifferentDevices()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var alice = new DeviceIdentityStore(
            CreateStorage("alice"),
            "alice");

        var bob = new DeviceIdentityStore(
            CreateStorage("bob"),
            "bob");

        var first = await alice.GetOrCreateAsync(TestContext.Current.CancellationToken);
        var second = await bob.GetOrCreateAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(first.DeviceId, second.DeviceId);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
