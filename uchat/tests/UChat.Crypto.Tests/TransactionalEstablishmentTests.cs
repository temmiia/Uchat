using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Identity;
using UChat.Crypto.PreKeys;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Tests;

[SupportedOSPlatform("windows")]
public sealed class TransactionalEstablishmentTests
    : IDisposable
{
    private static CancellationToken Ct =>
        TestContext.Current.CancellationToken;

    private readonly string _directory =
        Path.Combine(
            Path.GetTempPath(),
            "UChat.Crypto.Tests",
            Guid.NewGuid().ToString("N"));

    private sealed class Peers : IDisposable
    {
        public required LocalEncryptionDevice Alice
        { get; init; }

        public required LocalEncryptionDevice Bob
        { get; init; }

        public required EncryptionDeviceResponse Sender
        { get; init; }

        public required PreKeyBundleResponse Bundle
        { get; init; }

        public required TransactionalCryptoStore AliceStore
        { get; init; }

        public required TransactionalCryptoStore BobStore
        { get; init; }

        public TransactionalSessionEstablishment AliceSetup =>
            new(AliceStore);

        public TransactionalSessionEstablishment BobSetup =>
            new(BobStore);

        public TransactionalRatchetService AliceRatchet =>
            new(AliceStore);

        public TransactionalRatchetService BobRatchet =>
            new(BobStore);

        public string OneTimeStorageKey =>
            $"prekey.v1.{Bob.Address.DeviceId:N}.{Bundle.OneTimePreKey!.KeyId:N}";

        public string SignedStorageKey =>
            $"prekey.v1.{Bob.Address.DeviceId:N}.{Bundle.SignedPreKey.KeyId:N}";

        public InitialEncryptedMessage Start(
            string text = "Hello Bob") =>
            AliceSetup.Initiate(
                Alice,
                Sender,
                Bob.Address,
                Bundle,
                Bundle.Device.IdentityPublicKey,
                Encoding.UTF8.GetBytes(text));

        public byte[] Accept(
            InitialEncryptedMessage message) =>
            BobSetup.Accept(
                Bob,
                Alice.Address,
                Sender.IdentityPublicKey,
                message,
                DateTime.UtcNow);

        public void Dispose()
        {
            Alice.Dispose();
            Bob.Dispose();
        }
    }

    private static EncryptionDeviceResponse MapDevice(
        LocalEncryptionDevice device)
    {
        var registration =
            device.CreateRegistration("Test device");

        return new EncryptionDeviceResponse(
            device.Address.AccountId,
            registration.DeviceId,
            registration.DeviceName,
            registration.IdentityPublicKey,
            registration.AgreementPublicKey,
            registration.AgreementSignature,
            registration.ProtocolVersion,
            DateTime.UtcNow);
    }

    private static PreKeyResponse MapKey(
        PublishPreKeyRequest key) =>
        new(
            key.KeyId,
            key.PublicKey,
            key.Signature,
            key.IsOneTime,
            key.ExpiresAtUtc);

    private async Task<Peers> CreatePeersAsync()
    {
        var aliceStore = new TransactionalCryptoStore(
            "alice", "test-server", _directory);

        var bobStore = new TransactionalCryptoStore(
            "bob", "test-server", _directory);

        var aliceStorage =
            new TransactionalSecureStorage(aliceStore);

        var bobStorage =
            new TransactionalSecureStorage(bobStore);

        var alice =
            await new LocalEncryptionDeviceStore(
                aliceStorage, "alice")
                .GetOrCreateAsync(Ct);

        var bob =
            await new LocalEncryptionDeviceStore(
                bobStorage, "bob")
                .GetOrCreateAsync(Ct);

        var preKeys =
            new LocalPreKeyStore(bobStorage, bob);

        var signed =
            await preKeys.CreateAsync(false, Ct);

        var oneTime =
            await preKeys.CreateAsync(true, Ct);

        return new Peers
        {
            Alice = alice,
            Bob = bob,
            Sender = MapDevice(alice),

            Bundle = new PreKeyBundleResponse(
                MapDevice(bob),
                MapKey(signed),
                MapKey(oneTime)),

            AliceStore = aliceStore,
            BobStore = bobStore
        };
    }

    [Fact]
    public async Task InitialMessage_IsDecryptedAndPersisted()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        var plaintext = peers.Accept(initial);

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(plaintext));

        var saved = peers.BobRatchet.GetReceivedMessage(
            initial.Handshake.SessionId,
            initial.Message.MessageId);

        Assert.Equal(plaintext, saved);
    }

    [Fact]
    public async Task InitialOutbox_SurvivesServiceRecreation()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        var service =
            new TransactionalSessionEstablishment(
                peers.AliceStore);

        Assert.Equal(
            initial,
            service.GetPendingInitial(
                initial.Handshake.SessionId,
                initial.Message.MessageId));
    }

    [Fact]
    public async Task AcceptedHandshake_ConsumesOneTimeKey()
    {
        using var peers = await CreatePeersAsync();

        peers.Accept(peers.Start());

        Assert.False(peers.BobStore.Execute(
            tx => tx.Exists(peers.OneTimeStorageKey)));

        Assert.True(peers.BobStore.Execute(
            tx => tx.Exists(peers.SignedStorageKey)));
    }

    [Fact]
    public async Task ReplayedHandshake_IsRejected()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        peers.Accept(initial);

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Accept(initial));
    }

    [Fact]
    public async Task SameOneTimeKey_NewSessionIsRejected()
    {
        using var peers = await CreatePeersAsync();

        var first = peers.Start("First");
        var second = peers.Start("Second");

        Assert.NotEqual(
            first.Handshake.SessionId,
            second.Handshake.SessionId);

        peers.Accept(first);

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Accept(second));
    }

    [Fact]
    public async Task TamperedMessage_DoesNotConsumePreKey()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        var bytes = Convert.FromBase64String(
            initial.Message.Ciphertext);

        bytes[^1] ^= 1;

        var modified = initial with
        {
            Message = initial.Message with
            {
                Ciphertext =
                    Convert.ToBase64String(bytes)
            }
        };

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Accept(modified));

        Assert.True(peers.BobStore.Execute(
            tx => tx.Exists(peers.OneTimeStorageKey)));

        Assert.False(peers.BobStore.Execute(
            tx => tx.Exists(
                $"session.v1.{initial.Handshake.SessionId:N}")));

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(
                peers.Accept(initial)));
    }

    [Fact]
    public async Task EstablishedPeers_Exchange100Messages()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        peers.Accept(initial);

        var id = initial.Handshake.SessionId;

        for (var i = 0; i < 100; i++)
        {
            var sender = i % 2 == 0
                ? peers.BobRatchet
                : peers.AliceRatchet;

            var receiver = i % 2 == 0
                ? peers.AliceRatchet
                : peers.BobRatchet;

            var plaintext =
                Encoding.UTF8.GetBytes($"Message {i}");

            var encrypted =
                sender.Encrypt(id, plaintext);

            Assert.Equal(
                plaintext,
                receiver.Decrypt(id, encrypted));
        }
    }

    [Fact]
    public async Task InitialAcknowledgement_RemovesOutbox()
    {
        using var peers = await CreatePeersAsync();

        var initial = peers.Start();

        var id = initial.Handshake.SessionId;
        var messageId = initial.Message.MessageId;

        Assert.True(
            peers.AliceSetup.AcknowledgeInitial(
                id, messageId));

        Assert.Null(
            peers.AliceSetup.GetPendingInitial(
                id, messageId));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(
                _directory, recursive: true);
    }
}
