using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed class PersistentRatchetTests
{
    private static CancellationToken Ct =>
        TestContext.Current.CancellationToken;

    private sealed class MemoryStorage : ISecureStorage
    {
        private readonly Dictionary<string, byte[]> _data = new();

        public bool FailWrites { get; set; }

        public Task SaveAsync(
            string key,
            byte[] value,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (FailWrites)
                throw new IOException(
                    "Simulated storage failure.");

            if (_data.Remove(key, out var previous))
                CryptographicOperations.ZeroMemory(previous);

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

    private sealed class Peers
    {
        public Guid Id { get; } = Guid.NewGuid();

        public MemoryStorage AliceStorage { get; } = new();

        public MemoryStorage BobStorage { get; } = new();

        public PersistentRatchetService Alice =>
            new(AliceStorage);

        public PersistentRatchetService Bob =>
            new(BobStorage);

        public async Task InitializeAsync()
        {
            var root = RandomNumberGenerator.GetBytes(32);
            var transcript = RandomNumberGenerator.GetBytes(32);

            var privateKey =
                X25519KeyAgreement.GeneratePrivateKey();

            try
            {
                using var alice =
                    DoubleRatchetSession.CreateInitiator(
                        Id, root, transcript,
                        X25519KeyAgreement.GetPublicKey(
                            privateKey));

                using var bob =
                    DoubleRatchetSession.CreateResponder(
                        Id, root, transcript, privateKey);

                await Alice.CreateAsync(alice, Ct);
                await Bob.CreateAsync(bob, Ct);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(root);

                CryptographicOperations.ZeroMemory(
                    privateKey);
            }
        }
    }

    private static async Task<Peers> CreatePeersAsync()
    {
        var peers = new Peers();

        await peers.InitializeAsync();

        return peers;
    }

    private static Task<EncryptedMessageEnvelope> Send(
        PersistentRatchetService service,
        Guid id,
        string text) =>
        service.EncryptAsync(
            id, Encoding.UTF8.GetBytes(text), Ct);

    private static async Task<string> Receive(
        PersistentRatchetService service,
        Guid id,
        EncryptedMessageEnvelope envelope)
    {
        var plaintext = await service.DecryptAsync(
            id, envelope, Ct);

        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    [Fact]
    public async Task Session_SurvivesServiceRestart()
    {
        var peers = await CreatePeersAsync();

        var first = await Send(
            peers.Alice, peers.Id, "First");

        Assert.Equal("First", await Receive(
            peers.Bob, peers.Id, first));

        var second = await Send(
            peers.Alice, peers.Id, "Second");

        Assert.Equal("Second", await Receive(
            peers.Bob, peers.Id, second));

        Assert.Equal(
            first.Header.MessageNumber + 1,
            second.Header.MessageNumber);
    }

    [Fact]
    public async Task BothPeers_ContinueAfterDhRotation()
    {
        var peers = await CreatePeersAsync();

        for (var i = 0; i < 30; i++)
        {
            var a = await Send(
                peers.Alice, peers.Id, $"Alice {i}");

            Assert.Equal($"Alice {i}", await Receive(
                peers.Bob, peers.Id, a));

            var b = await Send(
                peers.Bob, peers.Id, $"Bob {i}");

            Assert.Equal($"Bob {i}", await Receive(
                peers.Alice, peers.Id, b));
        }
    }

    [Fact]
    public async Task SkippedKeys_SurviveRestart()
    {
        var peers = await CreatePeersAsync();

        var first = await Send(
            peers.Alice, peers.Id, "First");

        var second = await Send(
            peers.Alice, peers.Id, "Second");

        Assert.Equal("Second", await Receive(
            peers.Bob, peers.Id, second));

        Assert.Equal("First", await Receive(
            peers.Bob, peers.Id, first));
    }

    [Fact]
    public async Task Replay_IsRejectedAfterRestart()
    {
        var peers = await CreatePeersAsync();

        var message = await Send(
            peers.Alice, peers.Id, "Hello");

        await Receive(peers.Bob, peers.Id, message);

        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => peers.Bob.DecryptAsync(
                peers.Id, message, Ct));
    }

    [Fact]
    public async Task FailedEncryptionSave_DoesNotAdvanceCounter()
    {
        var peers = await CreatePeersAsync();

        peers.AliceStorage.FailWrites = true;

        await Assert.ThrowsAsync<IOException>(
            () => Send(peers.Alice, peers.Id, "Failed"));

        peers.AliceStorage.FailWrites = false;

        var message = await Send(
            peers.Alice, peers.Id, "Success");

        Assert.Equal(0UL, message.Header.MessageNumber);

        Assert.Equal("Success", await Receive(
            peers.Bob, peers.Id, message));
    }

    [Fact]
    public async Task FailedDecryptionSave_AllowsRetry()
    {
        var peers = await CreatePeersAsync();

        var message = await Send(
            peers.Alice, peers.Id, "Hello");

        peers.BobStorage.FailWrites = true;

        await Assert.ThrowsAsync<IOException>(
            () => peers.Bob.DecryptAsync(
                peers.Id, message, Ct));

        peers.BobStorage.FailWrites = false;

        Assert.Equal("Hello", await Receive(
            peers.Bob, peers.Id, message));
    }

    [Fact]
    public async Task ExistingSession_CannotBeOverwritten()
    {
        var peers = await CreatePeersAsync();

        var store = new RatchetSessionStore(
            peers.AliceStorage);

        using var session =
            await store.LoadAsync(peers.Id, Ct)
            ?? throw new InvalidOperationException();

        await Assert.ThrowsAsync<CryptographicException>(
            () => peers.Alice.CreateAsync(session, Ct));
    }

    [Fact]
    public async Task Snapshot_WrongSessionId_IsRejected()
    {
        var peers = await CreatePeersAsync();

        using var session =
            await new RatchetSessionStore(
                peers.AliceStorage)
                .LoadAsync(peers.Id, Ct)
            ?? throw new InvalidOperationException();

        var snapshot = session.ExportState();

        try
        {
            Assert.Throws<CryptographicException>(
                () => DoubleRatchetSession.Restore(
                    snapshot, Guid.NewGuid()));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(snapshot);
        }
    }

    [Fact]
    public void CorruptedSnapshot_IsRejected()
    {
        Assert.Throws<CryptographicException>(
            () => DoubleRatchetSession.Restore(
                new byte[] { 1, 2, 3 },
                Guid.NewGuid()));
    }

    [Fact]
    public async Task ConcurrentEncryption_UsesUniqueCounters()
    {
        var peers = await CreatePeersAsync();

        var tasks = Enumerable.Range(0, 30)
            .Select(i => Send(
                peers.Alice,
                peers.Id,
                $"Message {i}"));

        var messages = await Task.WhenAll(tasks);

        Assert.Equal(30, messages.Select(
            x => x.Header.MessageNumber)
            .Distinct().Count());

        foreach (var message in messages
                     .OrderBy(x => x.Header.MessageNumber))
        {
            await Receive(
                peers.Bob, peers.Id, message);
        }
    }
}
