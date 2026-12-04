using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Identity;
using UChat.Crypto.PreKeys;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed partial class InitialKeyAgreementTests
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

            if (_data.Remove(key, out var previous))
                CryptographicOperations.ZeroMemory(previous);

            _data[key] = value.ToArray();

            return Task.CompletedTask;
        }

        public Task<byte[]?> LoadAsync(
            string key,
            CancellationToken ct = default) =>
            Task.FromResult(
                _data.TryGetValue(key, out var value)
                    ? value.ToArray()
                    : null);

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

    private sealed class Exchange : IDisposable
    {
        public required LocalEncryptionDevice Alice { get; init; }

        public required LocalEncryptionDevice Bob { get; init; }

        public required EncryptionDeviceResponse Sender { get; init; }

        public required PreKeyBundleResponse Bundle { get; init; }

        public required byte[] EphemeralPrivate { get; init; }

        public required byte[] SignedPrivate { get; init; }

        public required byte[] OneTimePrivate { get; init; }

        public Guid SessionId { get; } = Guid.NewGuid();

        public byte[] EphemeralPublic =>
            X25519KeyAgreement.GetPublicKey(
                EphemeralPrivate);

        public byte[] Transcript =>
            HandshakeTranscript.ComputeHash(
                SessionId,
                Sender,
                Bundle,
                EphemeralPublic);

        public byte[] Initiate(byte[]? context = null) =>
            InitialKeyAgreement.Initiate(
                Alice,
                EphemeralPrivate,
                Convert.FromBase64String(
                    Bundle.Device.AgreementPublicKey),
                Convert.FromBase64String(
                    Bundle.SignedPreKey.PublicKey),
                Convert.FromBase64String(
                    Bundle.OneTimePreKey!.PublicKey),
                context ?? Transcript);

        public byte[] Respond(byte[]? context = null) =>
            InitialKeyAgreement.Respond(
                Bob,
                SignedPrivate,
                OneTimePrivate,
                Convert.FromBase64String(
                    Sender.AgreementPublicKey),
                EphemeralPublic,
                context ?? Transcript);

        public void Dispose()
        {
            Alice.Dispose();
            Bob.Dispose();

            CryptographicOperations.ZeroMemory(
                EphemeralPrivate);

            CryptographicOperations.ZeroMemory(
                SignedPrivate);

            CryptographicOperations.ZeroMemory(
                OneTimePrivate);
        }
    }

    private static EncryptionDeviceResponse MapDevice(
        LocalEncryptionDevice device)
    {
        var request = device.CreateRegistration("Test PC");

        return new EncryptionDeviceResponse(
            device.Address.AccountId,
            request.DeviceId,
            request.DeviceName,
            request.IdentityPublicKey,
            request.AgreementPublicKey,
            request.AgreementSignature,
            request.ProtocolVersion,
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

    private static async Task<Exchange> CreateExchangeAsync()
    {
        var aliceStorage = new MemoryStorage();
        var bobStorage = new MemoryStorage();

        var alice = await new LocalEncryptionDeviceStore(
            aliceStorage, "alice").GetOrCreateAsync(Ct);

        var bob = await new LocalEncryptionDeviceStore(
            bobStorage, "bob").GetOrCreateAsync(Ct);

        var keys = new LocalPreKeyStore(
            bobStorage, bob);

        var signed = await keys.CreateAsync(false, Ct);
        var oneTime = await keys.CreateAsync(true, Ct);

        var bundle = new PreKeyBundleResponse(
            MapDevice(bob),
            MapKey(signed),
            MapKey(oneTime));

        PreKeyBundleValidator.Validate(
            bundle,
            bob.Address,
            DateTime.UtcNow);

        return new Exchange
        {
            Alice = alice,
            Bob = bob,
            Sender = MapDevice(alice),
            Bundle = bundle,

            EphemeralPrivate =
                X25519KeyAgreement.GeneratePrivateKey(),

            SignedPrivate =
                await keys.LoadPrivateKeyAsync(
                    signed.KeyId, Ct),

            OneTimePrivate =
                await keys.LoadPrivateKeyAsync(
                    oneTime.KeyId, Ct)
        };
    }

    [Fact]
    public async Task AliceAndBob_DeriveSameSecret()
    {
        using var exchange = await CreateExchangeAsync();

        var aliceSecret = exchange.Initiate();
        var bobSecret = exchange.Respond();

        try
        {
            Assert.Equal(32, aliceSecret.Length);
            Assert.Equal(aliceSecret, bobSecret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aliceSecret);
            CryptographicOperations.ZeroMemory(bobSecret);
        }
    }

    [Fact]
    public async Task DifferentTranscripts_ProduceDifferentSecrets()
    {
        using var exchange = await CreateExchangeAsync();

        var modified = exchange.Transcript;

        modified[0] ^= 1;

        var first = exchange.Initiate();
        var second = exchange.Respond(modified);

        try
        {
            Assert.False(
                CryptographicOperations.FixedTimeEquals(
                    first, second));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(first);
            CryptographicOperations.ZeroMemory(second);
        }
    }

    [Fact]
    public async Task Transcript_BindsSessionId()
    {
        using var exchange = await CreateExchangeAsync();

        var modified = HandshakeTranscript.ComputeHash(
            Guid.NewGuid(),
            exchange.Sender,
            exchange.Bundle,
            exchange.EphemeralPublic);

        Assert.False(
            exchange.Transcript.SequenceEqual(modified));
    }

    [Fact]
    public async Task Transcript_RequiresOneTimePreKey()
    {
        using var exchange = await CreateExchangeAsync();

        var modified = exchange.Bundle with
        {
            OneTimePreKey = null
        };

        Assert.Throws<CryptographicException>(
            () => HandshakeTranscript.ComputeHash(
                exchange.SessionId,
                exchange.Sender,
                modified,
                exchange.EphemeralPublic));
    }

    [Fact]
    public async Task Agreement_RejectsZeroPublicKey()
    {
        using var exchange = await CreateExchangeAsync();

        Assert.Throws<CryptographicException>(
            () => InitialKeyAgreement.Initiate(
                exchange.Alice,
                exchange.EphemeralPrivate,
                new byte[32],
                Convert.FromBase64String(
                    exchange.Bundle.SignedPreKey.PublicKey),
                Convert.FromBase64String(
                    exchange.Bundle.OneTimePreKey!.PublicKey),
                exchange.Transcript));
    }

    [Fact]
    public async Task AliceAndBob_FirstEncryptedMessage()
    {
        using var exchange = await CreateExchangeAsync();

        var aliceRoot = exchange.Initiate();
        var bobRoot = exchange.Respond();

        var info = Encoding.UTF8.GetBytes(
            "UChat.Test.InitialMessage.v1");

        var aliceKey = KeyDerivation.DeriveKey(
            aliceRoot, exchange.Transcript, info);

        var bobKey = KeyDerivation.DeriveKey(
            bobRoot, exchange.Transcript, info);

        try
        {
            var plaintext = Encoding.UTF8.GetBytes(
                "Hello Bob! Encrypted by UChat.");

            var encrypted = AuthenticatedEncryption.Encrypt(
                aliceKey,
                plaintext,
                exchange.Transcript);

            var decrypted = AuthenticatedEncryption.Decrypt(
                bobKey,
                encrypted,
                exchange.Transcript);

            Assert.Equal(plaintext, decrypted);

            encrypted[^1] ^= 1;

            Assert.ThrowsAny<CryptographicException>(
                () => AuthenticatedEncryption.Decrypt(
                    bobKey,
                    encrypted,
                    exchange.Transcript));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aliceRoot);
            CryptographicOperations.ZeroMemory(bobRoot);
            CryptographicOperations.ZeroMemory(aliceKey);
            CryptographicOperations.ZeroMemory(bobKey);
        }
    }
}

