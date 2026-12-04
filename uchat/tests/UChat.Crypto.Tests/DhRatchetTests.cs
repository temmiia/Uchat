using System.Security.Cryptography;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed class DhRatchetTests
{
    [Fact]
    public void BothPeers_DeriveSameRootAndChain()
    {
        var root = RandomNumberGenerator.GetBytes(32);

        var alice = X25519KeyAgreement.GeneratePrivateKey();
        var bob = X25519KeyAgreement.GeneratePrivateKey();

        var a = RootKeyRatchet.Advance(
            root,
            alice,
            X25519KeyAgreement.GetPublicKey(bob));

        var b = RootKeyRatchet.Advance(
            root,
            bob,
            X25519KeyAgreement.GetPublicKey(alice));

        Assert.Equal(a.RootKey, b.RootKey);
        Assert.Equal(a.ChainKey, b.ChainKey);

        Assert.False(root.SequenceEqual(a.RootKey));

        Assert.False(
            a.RootKey.SequenceEqual(a.ChainKey));
    }

    [Fact]
    public void NewDhKey_ChangesRootAndChain()
    {
        var root = RandomNumberGenerator.GetBytes(32);

        var alice = X25519KeyAgreement.GeneratePrivateKey();
        var bob = X25519KeyAgreement.GeneratePrivateKey();

        var bobPublic =
            X25519KeyAgreement.GetPublicKey(bob);

        var first = RootKeyRatchet.Advance(
            root, alice, bobPublic);

        var second = RootKeyRatchet.Advance(
            root,
            X25519KeyAgreement.GeneratePrivateKey(),
            bobPublic);

        Assert.False(
            first.RootKey.SequenceEqual(second.RootKey));

        Assert.False(
            first.ChainKey.SequenceEqual(second.ChainKey));
    }

    [Fact]
    public void RootRatchet_RejectsInvalidRoot()
    {
        Assert.Throws<CryptographicException>(
            () => RootKeyRatchet.Advance(
                new byte[31],
                new byte[32],
                new byte[32]));
    }

    [Fact]
    public void RootRatchet_RejectsZeroPublicKey()
    {
        Assert.Throws<CryptographicException>(
            () => RootKeyRatchet.Advance(
                RandomNumberGenerator.GetBytes(32),
                X25519KeyAgreement.GeneratePrivateKey(),
                new byte[32]));
    }

    [Fact]
    public void RootRatchet_MultipleRoundsStaySynchronized()
    {
        var aliceRoot = RandomNumberGenerator.GetBytes(32);
        var bobRoot = aliceRoot.ToArray();

        for (var i = 0; i < 50; i++)
        {
            var alice =
                X25519KeyAgreement.GeneratePrivateKey();

            var bob =
                X25519KeyAgreement.GeneratePrivateKey();

            var a = RootKeyRatchet.Advance(
                aliceRoot,
                alice,
                X25519KeyAgreement.GetPublicKey(bob));

            var b = RootKeyRatchet.Advance(
                bobRoot,
                bob,
                X25519KeyAgreement.GetPublicKey(alice));

            Assert.Equal(a.RootKey, b.RootKey);
            Assert.Equal(a.ChainKey, b.ChainKey);

            CryptographicOperations.ZeroMemory(aliceRoot);
            CryptographicOperations.ZeroMemory(bobRoot);

            aliceRoot = a.RootKey;
            bobRoot = b.RootKey;

            CryptographicOperations.ZeroMemory(alice);
            CryptographicOperations.ZeroMemory(bob);
            CryptographicOperations.ZeroMemory(a.ChainKey);
            CryptographicOperations.ZeroMemory(b.ChainKey);
        }

        CryptographicOperations.ZeroMemory(aliceRoot);
        CryptographicOperations.ZeroMemory(bobRoot);
    }

    [Fact]
    public void ChainRatchet_DoesNotModifyOriginalKey()
    {
        var chain = RandomNumberGenerator.GetBytes(32);
        var original = chain.ToArray();

        var first = ChainKeyRatchet.Advance(chain);
        var second = ChainKeyRatchet.Advance(chain);

        Assert.Equal(original, chain);

        Assert.Equal(
            first.NextChainKey, second.NextChainKey);

        Assert.Equal(
            first.MessageKey, second.MessageKey);
    }

    [Fact]
    public void ChainRatchet_MatchesExistingSymmetricRatchet()
    {
        var chain = RandomNumberGenerator.GetBytes(32);

        using var existing = new SymmetricRatchet(chain);

        for (var i = 0; i < 100; i++)
        {
            var expected = existing.NextMessageKey();
            var actual = ChainKeyRatchet.Advance(chain);

            Assert.Equal(
                expected.MessageKey,
                actual.MessageKey);

            CryptographicOperations.ZeroMemory(chain);

            chain = actual.NextChainKey;

            CryptographicOperations.ZeroMemory(
                actual.MessageKey);

            CryptographicOperations.ZeroMemory(
                expected.MessageKey);
        }

        CryptographicOperations.ZeroMemory(chain);
    }

    private static RatchetHeader CreateHeader() =>
        new(
            Guid.NewGuid(),
            Convert.ToBase64String(
                X25519KeyAgreement.GetPublicKey(
                    X25519KeyAgreement.GeneratePrivateKey())),
            0,
            0);

    [Fact]
    public void AssociatedData_IsDeterministic()
    {
        var header = CreateHeader();
        var id = Guid.NewGuid();
        var transcript = RandomNumberGenerator.GetBytes(32);

        var first = RatchetAssociatedData.Encode(
            header, id, transcript);

        var second = RatchetAssociatedData.Encode(
            header, id, transcript);

        Assert.Equal(first, second);
    }

    [Fact]
    public void ModifiedHeader_PreventsDecryption()
    {
        var header = CreateHeader();
        var id = Guid.NewGuid();

        var transcript =
            RandomNumberGenerator.GetBytes(32);

        var key = RandomNumberGenerator.GetBytes(32);

        var associatedData =
            RatchetAssociatedData.Encode(
                header, id, transcript);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key,
            new byte[] { 1, 2, 3 },
            associatedData);

        var modifiedHeaders = new[]
        {
            header with
            {
                MessageNumber = 1
            },
            header with
            {
                PreviousChainLength = 1
            },
            header with
            {
                SessionId = Guid.NewGuid()
            },
            header with
            {
                RatchetPublicKey =
                    CreateHeader().RatchetPublicKey
            }
        };

        foreach (var modified in modifiedHeaders)
        {
            var modifiedData =
                RatchetAssociatedData.Encode(
                    modified, id, transcript);

            Assert.ThrowsAny<CryptographicException>(
                () => AuthenticatedEncryption.Decrypt(
                    key, encrypted, modifiedData));
        }
    }

    [Fact]
    public void ModifiedMessageId_PreventsDecryption()
    {
        var header = CreateHeader();
        var transcript = RandomNumberGenerator.GetBytes(32);
        var key = RandomNumberGenerator.GetBytes(32);

        var first = RatchetAssociatedData.Encode(
            header, Guid.NewGuid(), transcript);

        var second = RatchetAssociatedData.Encode(
            header, Guid.NewGuid(), transcript);

        var encrypted = AuthenticatedEncryption.Encrypt(
            key, new byte[] { 1, 2, 3 }, first);

        Assert.ThrowsAny<CryptographicException>(
            () => AuthenticatedEncryption.Decrypt(
                key, encrypted, second));
    }
}
