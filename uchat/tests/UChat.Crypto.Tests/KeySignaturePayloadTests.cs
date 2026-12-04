using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Tests;

public sealed class KeySignaturePayloadTests
{
    [Fact]
    public void DeviceSignature_IsValid()
    {
        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();
        var identityPublic = generator.ExportPublicKey(identity);

        var agreementPublic = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        var payload = KeySignaturePayload.ForDeviceAgreement(
            "alice",
            Guid.NewGuid(),
            identityPublic,
            agreementPublic);

        var signature = generator.Sign(identity, payload);

        Assert.True(generator.Verify(
            identityPublic, payload, signature));
    }

    [Fact]
    public void DeviceSignature_RejectsAccountSubstitution()
    {
        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();
        var publicKey = generator.ExportPublicKey(identity);
        var agreement = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        var deviceId = Guid.NewGuid();

        var original = KeySignaturePayload.ForDeviceAgreement(
            "alice", deviceId, publicKey, agreement);

        var modified = KeySignaturePayload.ForDeviceAgreement(
            "bob", deviceId, publicKey, agreement);

        Assert.False(generator.Verify(
            publicKey,
            modified,
            generator.Sign(identity, original)));
    }

    [Fact]
    public void DeviceSignature_RejectsDeviceSubstitution()
    {
        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();
        var publicKey = generator.ExportPublicKey(identity);
        var agreement = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        var original = KeySignaturePayload.ForDeviceAgreement(
            "alice", Guid.NewGuid(), publicKey, agreement);

        var modified = KeySignaturePayload.ForDeviceAgreement(
            "alice", Guid.NewGuid(), publicKey, agreement);

        Assert.False(generator.Verify(
            publicKey,
            modified,
            generator.Sign(identity, original)));
    }

    [Fact]
    public void PreKeySignature_RejectsExpirationChange()
    {
        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();
        var publicKey = generator.ExportPublicKey(identity);

        var preKey = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        var deviceId = Guid.NewGuid();
        var keyId = Guid.NewGuid();
        var expiration = DateTime.UtcNow.AddDays(7);

        var original = KeySignaturePayload.ForPreKey(
            "alice", deviceId, keyId,
            preKey, true, expiration);

        var modified = KeySignaturePayload.ForPreKey(
            "alice", deviceId, keyId,
            preKey, true, expiration.AddDays(1));

        Assert.False(generator.Verify(
            publicKey,
            modified,
            generator.Sign(identity, original)));
    }

    [Fact]
    public void PreKeySignature_RejectsKeyTypeChange()
    {
        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();
        var publicKey = generator.ExportPublicKey(identity);

        var preKey = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        var deviceId = Guid.NewGuid();
        var keyId = Guid.NewGuid();
        var expiration = DateTime.UtcNow.AddDays(7);

        var original = KeySignaturePayload.ForPreKey(
            "alice", deviceId, keyId,
            preKey, true, expiration);

        var modified = KeySignaturePayload.ForPreKey(
            "alice", deviceId, keyId,
            preKey, false, expiration);

        Assert.False(generator.Verify(
            publicKey,
            modified,
            generator.Sign(identity, original)));
    }

    [Fact]
    public void PreKeyPayload_IsDeterministic()
    {
        var deviceId = Guid.NewGuid();
        var keyId = Guid.NewGuid();
        var expiration = DateTime.UtcNow.AddDays(7);

        var key = X25519KeyAgreement.GetPublicKey(
            X25519KeyAgreement.GeneratePrivateKey());

        Assert.Equal(
            KeySignaturePayload.ForPreKey(
                "alice", deviceId, keyId,
                key, true, expiration),
            KeySignaturePayload.ForPreKey(
                "alice", deviceId, keyId,
                key, true, expiration));
    }
}
