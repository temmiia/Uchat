using System.Security.Cryptography;
using UChat.Crypto.Primitives;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed class SymmetricRatchetTests
{
    [Fact]
    public void SameChain_ProducesSameMessageKeys()
    {
        var root = RandomNumberGenerator.GetBytes(32);

        using var first = new SymmetricRatchet(root);
        using var second = new SymmetricRatchet(root);

        for (var i = 0; i < 100; i++)
        {
            var a = first.NextMessageKey();
            var b = second.NextMessageKey();

            Assert.Equal(a.MessageNumber, b.MessageNumber);
            Assert.Equal(a.MessageKey, b.MessageKey);

            CryptographicOperations.ZeroMemory(a.MessageKey);
            CryptographicOperations.ZeroMemory(b.MessageKey);
        }
    }

    [Fact]
    public void ConsecutiveMessages_UseDifferentKeys()
    {
        using var ratchet = new SymmetricRatchet(
            RandomNumberGenerator.GetBytes(32));

        var keys = Enumerable.Range(0, 100)
            .Select(_ => ratchet.NextMessageKey())
            .ToArray();

        Assert.Equal(100, keys.Select(
            x => Convert.ToHexString(x.MessageKey))
            .Distinct().Count());

        foreach (var key in keys)
            CryptographicOperations.ZeroMemory(key.MessageKey);
    }

    [Fact]
    public void MessageCounter_Increases()
    {
        using var ratchet = new SymmetricRatchet(
            RandomNumberGenerator.GetBytes(32));

        for (ulong i = 0; i < 100; i++)
        {
            var result = ratchet.NextMessageKey();

            Assert.Equal(i, result.MessageNumber);

            CryptographicOperations.ZeroMemory(
                result.MessageKey);
        }
    }

    [Fact]
    public void InvalidChainKey_IsRejected()
    {
        Assert.Throws<CryptographicException>(
            () => new SymmetricRatchet(new byte[31]));
    }

    [Fact]
    public void DisposedRatchet_CannotGenerateKeys()
    {
        var ratchet = new SymmetricRatchet(
            RandomNumberGenerator.GetBytes(32));

        ratchet.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => ratchet.NextMessageKey());
    }

    [Fact]
    public void CounterOverflow_IsRejected()
    {
        using var ratchet = new SymmetricRatchet(
            RandomNumberGenerator.GetBytes(32),
            ulong.MaxValue);

        Assert.Throws<CryptographicException>(
            () => ratchet.NextMessageKey());
    }

    [Fact]
    public void DirectionalChains_MatchOppositePeer()
    {
        var root = RandomNumberGenerator.GetBytes(32);
        var transcript = RandomNumberGenerator.GetBytes(32);

        using var alice = new DirectionalRatchets(
            root, transcript, true);

        using var bob = new DirectionalRatchets(
            root, transcript, false);

        var aliceSend = alice.Sending.NextMessageKey();
        var bobReceive = bob.Receiving.NextMessageKey();

        var bobSend = bob.Sending.NextMessageKey();
        var aliceReceive = alice.Receiving.NextMessageKey();

        Assert.Equal(
            aliceSend.MessageKey,
            bobReceive.MessageKey);

        Assert.Equal(
            bobSend.MessageKey,
            aliceReceive.MessageKey);

        Assert.False(
            aliceSend.MessageKey.SequenceEqual(
                bobSend.MessageKey));
    }

    [Fact]
    public void AliceAndBob_Exchange100EncryptedMessages()
    {
        var root = RandomNumberGenerator.GetBytes(32);
        var transcript = RandomNumberGenerator.GetBytes(32);

        using var alice = new DirectionalRatchets(
            root, transcript, true);

        using var bob = new DirectionalRatchets(
            root, transcript, false);

        for (var i = 0; i < 100; i++)
        {
            var sender = i % 2 == 0 ? alice : bob;
            var receiver = i % 2 == 0 ? bob : alice;

            var send = sender.Sending.NextMessageKey();
            var receive = receiver.Receiving.NextMessageKey();

            try
            {
                var plaintext =
                    System.Text.Encoding.UTF8.GetBytes(
                        $"UChat encrypted message {i}");

                var ciphertext =
                    AuthenticatedEncryption.Encrypt(
                        send.MessageKey,
                        plaintext,
                        transcript);

                var decrypted =
                    AuthenticatedEncryption.Decrypt(
                        receive.MessageKey,
                        ciphertext,
                        transcript);

                Assert.Equal(plaintext, decrypted);
                Assert.Equal(
                    send.MessageNumber,
                    receive.MessageNumber);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    send.MessageKey);

                CryptographicOperations.ZeroMemory(
                    receive.MessageKey);
            }
        }
    }
}
