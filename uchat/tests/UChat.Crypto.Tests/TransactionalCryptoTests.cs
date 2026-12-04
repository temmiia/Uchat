using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Primitives;
using UChat.Crypto.Sessions;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Tests;

[SupportedOSPlatform("windows")]
public sealed class TransactionalCryptoTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(
            Path.GetTempPath(),
            "UChat.Crypto.Tests",
            Guid.NewGuid().ToString("N"));

    private TransactionalCryptoStore CreateStore(
        string account = "alice") =>
        new(account, "test-server", _directory);

    private sealed class Peers
    {
        public required Guid Id { get; init; }

        public required TransactionalRatchetService Alice
        { get; init; }

        public required TransactionalRatchetService Bob
        { get; init; }
    }

    private Peers CreatePeers()
    {
        var root = RandomNumberGenerator.GetBytes(32);
        var transcript = RandomNumberGenerator.GetBytes(32);

        var bobPrivate =
            X25519KeyAgreement.GeneratePrivateKey();

        var id = Guid.NewGuid();

        try
        {
            using var alice =
                DoubleRatchetSession.CreateInitiator(
                    id, root, transcript,
                    X25519KeyAgreement.GetPublicKey(
                        bobPrivate));

            using var bob =
                DoubleRatchetSession.CreateResponder(
                    id, root, transcript, bobPrivate);

            var aliceService =
                new TransactionalRatchetService(
                    CreateStore("alice"));

            var bobService =
                new TransactionalRatchetService(
                    CreateStore("bob"));

            aliceService.Create(alice);
            bobService.Create(bob);

            return new Peers
            {
                Id = id,
                Alice = aliceService,
                Bob = bobService
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
            CryptographicOperations.ZeroMemory(bobPrivate);
        }
    }

    [Fact]
    public void Records_SurviveReopen()
    {
        var value = new byte[] { 1, 2, 3 };

        CreateStore().Execute(tx =>
        {
            tx.Insert("test", value);
            return true;
        });

        var loaded = CreateStore().Execute(
            tx => tx.Load("test"));

        Assert.Equal(value, loaded);
    }

    [Fact]
    public void FailedTransaction_RollsBackAllWrites()
    {
        var store = CreateStore();

        Assert.Throws<InvalidOperationException>(
            () => store.Execute<bool>(tx =>
            {
                tx.Insert("session", new byte[] { 1 });
                tx.Insert("message", new byte[] { 2 });

                throw new InvalidOperationException();
            }));

        Assert.False(store.Execute(
            tx => tx.Exists("session")));

        Assert.False(store.Execute(
            tx => tx.Exists("message")));
    }

    [Fact]
    public void FailedTransaction_RollsBackDeletion()
    {
        var store = CreateStore();

        store.Execute(tx =>
        {
            tx.Insert("prekey", new byte[] { 1 });
            return true;
        });

        Assert.Throws<InvalidOperationException>(
            () => store.Execute<bool>(tx =>
            {
                tx.Delete("prekey");
                tx.Insert("session", new byte[] { 2 });

                throw new InvalidOperationException();
            }));

        Assert.True(store.Execute(
            tx => tx.Exists("prekey")));

        Assert.False(store.Execute(
            tx => tx.Exists("session")));
    }

    [Fact]
    public void Accounts_AreIsolated()
    {
        CreateStore("alice").Execute(tx =>
        {
            tx.Insert("secret", new byte[] { 1 });
            return true;
        });

        Assert.Null(CreateStore("bob").Execute(
            tx => tx.Load("secret")));
    }

    [Fact]
    public void Encryption_PersistsOutbox()
    {
        var peers = CreatePeers();

        var message = peers.Alice.Encrypt(
            peers.Id,
            Encoding.UTF8.GetBytes("Hello Bob"));

        var restarted =
            new TransactionalRatchetService(
                CreateStore("alice"));

        var pending = restarted.GetPendingMessage(
            peers.Id, message.MessageId);

        Assert.Equal(message, pending);

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(
                peers.Bob.Decrypt(peers.Id, pending!)));
    }

    [Fact]
    public void Decryption_PersistsInbox()
    {
        var peers = CreatePeers();

        var message = peers.Alice.Encrypt(
            peers.Id,
            Encoding.UTF8.GetBytes("Hello Bob"));

        peers.Bob.Decrypt(peers.Id, message);

        var restarted =
            new TransactionalRatchetService(
                CreateStore("bob"));

        var saved = restarted.GetReceivedMessage(
            peers.Id, message.MessageId);

        Assert.NotNull(saved);

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(saved!));
    }

    [Fact]
    public void Acknowledgement_RemovesOutboxRecord()
    {
        var peers = CreatePeers();

        var message = peers.Alice.Encrypt(
            peers.Id, new byte[] { 1 });

        Assert.True(
            peers.Alice.AcknowledgeDelivery(
                peers.Id, message.MessageId));

        Assert.Null(
            peers.Alice.GetPendingMessage(
                peers.Id, message.MessageId));
    }

    [Fact]
    public void Replay_IsRejectedAfterDatabaseReopen()
    {
        var peers = CreatePeers();

        var message = peers.Alice.Encrypt(
            peers.Id, new byte[] { 1 });

        peers.Bob.Decrypt(peers.Id, message);

        var restarted =
            new TransactionalRatchetService(
                CreateStore("bob"));

        Assert.ThrowsAny<CryptographicException>(
            () => restarted.Decrypt(
                peers.Id, message));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
