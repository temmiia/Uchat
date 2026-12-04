using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;

namespace UChat.Crypto.Tests;

public sealed class CryptoPrimitivesTests
{
    [Fact]
    public void Ed25519_GeneratesValidKeys()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var privateKey = generator.GenerateIdentity();

        var publicKey = generator.ExportPublicKey(
            privateKey);

        Assert.Equal(32, privateKey.Length);
        Assert.Equal(32, publicKey.Length);

        Assert.False(
            privateKey.SequenceEqual(publicKey));
    }

    [Fact]
    public void Ed25519_PublicKeyIsDeterministic()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var privateKey = generator.GenerateIdentity();

        Assert.Equal(
            generator.ExportPublicKey(privateKey),
            generator.ExportPublicKey(privateKey));
    }

    [Fact]
    public void Ed25519_SignatureIsValid()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var privateKey = generator.GenerateIdentity();

        var publicKey = generator.ExportPublicKey(
            privateKey);

        var message = Encoding.UTF8.GetBytes(
            "Hello UChat!");

        var signature = generator.Sign(
            privateKey, message);

        Assert.Equal(64, signature.Length);

        Assert.True(generator.Verify(
            publicKey, message, signature));
    }

    [Fact]
    public void Ed25519_ModifiedMessageIsRejected()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var privateKey = generator.GenerateIdentity();

        var publicKey = generator.ExportPublicKey(
            privateKey);

        byte[] message = [1, 2, 3];

        var signature = generator.Sign(
            privateKey, message);

        message[0] ^= 1;

        Assert.False(generator.Verify(
            publicKey, message, signature));
    }

    [Fact]
    public void Ed25519_WrongPublicKeyIsRejected()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var alice = generator.GenerateIdentity();
        var bob = generator.GenerateIdentity();

        byte[] message = [1, 2, 3];

        var signature = generator.Sign(alice, message);

        Assert.False(generator.Verify(
            generator.ExportPublicKey(bob),
            message,
            signature));
    }

    [Fact]
    public void Ed25519_Rfc8032_TestVector()
    {
        var generator = new Ed25519IdentityKeyGenerator();

        var privateKey = Convert.FromHexString(
            "9d61b19deffd5a60ba844af492ec2cc4" +
            "4449c5697b326919703bac031cae7f60");

        var expectedPublicKey = Convert.FromHexString(
            "d75a980182b10ab7d54bfed3c964073a" +
            "0ee172f3daa62325af021a68f707511a");

        var expectedSignature = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a" +
            "84877f1eb8e5d974d873e06522490155" +
            "5fb8821590a33bacc61e39701cf9b46b" +
            "d25bf5f0595bbe24655141438e7a100b");

        Assert.Equal(
            expectedPublicKey,
            generator.ExportPublicKey(privateKey));

        Assert.Equal(
            expectedSignature,
            generator.Sign(privateKey, []));

        Assert.True(generator.Verify(
            expectedPublicKey,
            [],
            expectedSignature));
    }

    [Fact]
    public void X25519_BothPartiesDeriveSameSecret()
    {
        var alice = X25519KeyAgreement.GeneratePrivateKey();
        var bob = X25519KeyAgreement.GeneratePrivateKey();

        var alicePublic =
            X25519KeyAgreement.GetPublicKey(alice);

        var bobPublic =
            X25519KeyAgreement.GetPublicKey(bob);

        var aliceSecret =
            X25519KeyAgreement.DeriveSharedSecret(
                alice, bobPublic);

        var bobSecret =
            X25519KeyAgreement.DeriveSharedSecret(
                bob, alicePublic);

        Assert.Equal(32, aliceSecret.Length);
        Assert.Equal(aliceSecret, bobSecret);
    }

    [Fact]
    public void X25519_RejectsZeroPublicKey()
    {
        var privateKey =
            X25519KeyAgreement.GeneratePrivateKey();

        Assert.Throws<CryptographicException>(() =>
            X25519KeyAgreement.DeriveSharedSecret(
                privateKey, new byte[32]));
    }

    [Fact]
    public void X25519_Rfc7748_TestVector()
    {
        var alice = Convert.FromHexString(
            "77076d0a7318a57d3c16c17251b26645" +
            "df4c2f87ebc0992ab177fba51db92c2a");

        var bobPublic = Convert.FromHexString(
            "de9edb7d7b7dc1b4d35b61c2ece43537" +
            "3f8343c85b78674dadfc7e146f882b4f");

        var expected = Convert.FromHexString(
            "4a5d9d5ba4ce2de1728e3bf480350f25" +
            "e07e21c947d19e3376f09b3c1e161742");

        Assert.Equal(
            expected,
            X25519KeyAgreement.DeriveSharedSecret(
                alice, bobPublic));
    }

    [Fact]
    public void Hkdf_Rfc5869_TestVector()
    {
        var ikm = Enumerable.Repeat(
            (byte)0x0b, 22).ToArray();

        var salt = Convert.FromHexString(
            "000102030405060708090a0b0c");

        var info = Convert.FromHexString(
            "f0f1f2f3f4f5f6f7f8f9");

        var expected = Convert.FromHexString(
            "3cb25f25faacd57a90434f64d0362f2a" +
            "2d2d0a90cf1a5a4c5db02d56ecc4c5bf" +
            "34007208d5b887185865");

        Assert.Equal(
            expected,
            KeyDerivation.DeriveKey(
                ikm, salt, info, 42));
    }

    [Fact]
    public void Hkdf_DifferentContextsProduceDifferentKeys()
    {
        var secret = RandomNumberGenerator.GetBytes(32);

        var first = KeyDerivation.DeriveKey(
            secret, [], "message"u8);

        var second = KeyDerivation.DeriveKey(
            secret, [], "session"u8);

        Assert.False(first.SequenceEqual(second));
    }

    [Fact]
    public void AesGcm_RoundTrip()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var plaintext = Encoding.UTF8.GetBytes(
            "Hello from encrypted UChat!");

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, plaintext);

        Assert.Equal(
            plaintext.Length + 28,
            encrypted.Length);

        Assert.Equal(
            plaintext,
            AuthenticatedEncryption.Decrypt(
                key, encrypted));
    }

    [Fact]
    public void AesGcm_WrongKeyIsRejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var wrongKey = RandomNumberGenerator.GetBytes(32);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, "Secret"u8);

        Assert.ThrowsAny<CryptographicException>(() =>
            AuthenticatedEncryption.Decrypt(
                wrongKey, encrypted));
    }

    [Fact]
    public void AesGcm_ModifiedCiphertextIsRejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, "Secret"u8);

        encrypted[^1] ^= 1;

        Assert.ThrowsAny<CryptographicException>(() =>
            AuthenticatedEncryption.Decrypt(
                key, encrypted));
    }

    [Fact]
    public void AesGcm_ModifiedAssociatedDataIsRejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, "Secret"u8, "alice-to-bob"u8);

        Assert.ThrowsAny<CryptographicException>(() =>
            AuthenticatedEncryption.Decrypt(
                key, encrypted, "alice-to-charlie"u8));
    }

    [Fact]
    public void AesGcm_RepeatedEncryptionUsesDifferentNonce()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var first = AuthenticatedEncryption.Encrypt(
            key, "Same message"u8);

        var second = AuthenticatedEncryption.Encrypt(
            key, "Same message"u8);

        Assert.False(
            first.Take(12).SequenceEqual(
                second.Take(12)));
    }

    [Fact]
    public void AesGcm_EmptyPlaintextRoundTrip()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, []);

        Assert.Empty(
            AuthenticatedEncryption.Decrypt(
                key, encrypted));
    }

    [Fact]
    public void AliceAndBob_EncryptedMessageRoundTrip()
    {
        var alice = X25519KeyAgreement.GeneratePrivateKey();
        var bob = X25519KeyAgreement.GeneratePrivateKey();

        var aliceSecret =
            X25519KeyAgreement.DeriveSharedSecret(
                alice,
                X25519KeyAgreement.GetPublicKey(bob));

        var bobSecret =
            X25519KeyAgreement.DeriveSharedSecret(
                bob,
                X25519KeyAgreement.GetPublicKey(alice));

        var aliceKey = KeyDerivation.DeriveKey(
            aliceSecret,
            [],
            "UChat.Test.Message.v1"u8);

        var bobKey = KeyDerivation.DeriveKey(
            bobSecret,
            [],
            "UChat.Test.Message.v1"u8);

        var plaintext = Encoding.UTF8.GetBytes(
            "UChat E2EE test!");

        var encrypted = AuthenticatedEncryption.Encrypt(
            aliceKey, plaintext);

        var decrypted = AuthenticatedEncryption.Decrypt(
            bobKey, encrypted);

        Assert.Equal(plaintext, decrypted);
    }
}
