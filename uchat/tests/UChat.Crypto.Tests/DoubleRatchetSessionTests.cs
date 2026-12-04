using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed class DoubleRatchetSessionTests
{
    private sealed class Peers : IDisposable
    {
        public DoubleRatchetSession Alice { get; }

        public DoubleRatchetSession Bob { get; }

        public Peers()
        {
            var root = RandomNumberGenerator.GetBytes(32);

            var transcript =
                RandomNumberGenerator.GetBytes(32);

            var bobPrivate =
                X25519KeyAgreement.GeneratePrivateKey();

            var sessionId = Guid.NewGuid();

            try
            {
                Alice =
                    DoubleRatchetSession.CreateInitiator(
                        sessionId,
                        root,
                        transcript,
                        X25519KeyAgreement.GetPublicKey(
                            bobPrivate));

                Bob =
                    DoubleRatchetSession.CreateResponder(
                        sessionId,
                        root,
                        transcript,
                        bobPrivate);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(root);

                CryptographicOperations.ZeroMemory(
                    bobPrivate);
            }
        }

        public void Dispose()
        {
            Alice.Dispose();
            Bob.Dispose();
        }
    }

    private static EncryptedMessageEnvelope Send(
        DoubleRatchetSession sender,
        string text) =>
        sender.Encrypt(
            Encoding.UTF8.GetBytes(text));

    private static string Receive(
        DoubleRatchetSession receiver,
        EncryptedMessageEnvelope envelope) =>
        Encoding.UTF8.GetString(
            receiver.Decrypt(envelope));

    [Fact]
    public void FirstMessage_IsDecrypted()
    {
        using var peers = new Peers();

        var message = Send(peers.Alice, "Hello Bob");

        Assert.Equal(
            "Hello Bob",
            Receive(peers.Bob, message));
    }

    [Fact]
    public void Responder_CanReply()
    {
        using var peers = new Peers();

        Receive(peers.Bob,
            Send(peers.Alice, "Hello"));

        var reply = Send(peers.Bob, "Hello Alice");

        Assert.Equal(
            "Hello Alice",
            Receive(peers.Alice, reply));
    }

    [Fact]
    public void Peers_Exchange200Messages()
    {
        using var peers = new Peers();

        for (var i = 0; i < 100; i++)
        {
            var a = $"Alice message {i}";
            var b = $"Bob message {i}";

            Assert.Equal(
                a,
                Receive(peers.Bob,
                    Send(peers.Alice, a)));

            Assert.Equal(
                b,
                Receive(peers.Alice,
                    Send(peers.Bob, b)));
        }
    }

    [Fact]
    public void Messages_CanArriveOutOfOrder()
    {
        using var peers = new Peers();

        var messages = Enumerable.Range(0, 20)
            .Select(i => Send(
                peers.Alice, $"Message {i}"))
            .ToArray();

        foreach (var i in Enumerable.Range(0, 20)
                     .Reverse())
        {
            Assert.Equal(
                $"Message {i}",
                Receive(peers.Bob, messages[i]));
        }
    }

    [Fact]
    public void Replay_IsRejected()
    {
        using var peers = new Peers();

        var message = Send(peers.Alice, "Hello");

        Receive(peers.Bob, message);

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(message));
    }

    [Fact]
    public void SkippedMessage_CannotBeReplayed()
    {
        using var peers = new Peers();

        var first = Send(peers.Alice, "First");
        var second = Send(peers.Alice, "Second");

        Assert.Equal(
            "Second",
            Receive(peers.Bob, second));

        Assert.Equal(
            "First",
            Receive(peers.Bob, first));

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(first));
    }

    [Fact]
    public void TamperedCiphertext_DoesNotAdvanceState()
    {
        using var peers = new Peers();

        var message = Send(peers.Alice, "Original");

        var bytes = Convert.FromBase64String(
            message.Ciphertext);

        bytes[^1] ^= 1;

        var modified = message with
        {
            Ciphertext =
                Convert.ToBase64String(bytes)
        };

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(modified));

        Assert.Equal(
            "Original",
            Receive(peers.Bob, message));

        Assert.Equal(
            "Next",
            Receive(peers.Bob,
                Send(peers.Alice, "Next")));
    }

    [Fact]
    public void TamperedSkippedMessage_DoesNotConsumeKey()
    {
        using var peers = new Peers();

        var first = Send(peers.Alice, "First");
        var second = Send(peers.Alice, "Second");

        Receive(peers.Bob, second);

        var bytes = Convert.FromBase64String(
            first.Ciphertext);

        bytes[^1] ^= 1;

        var modified = first with
        {
            Ciphertext =
                Convert.ToBase64String(bytes)
        };

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(modified));

        Assert.Equal(
            "First",
            Receive(peers.Bob, first));
    }

    [Fact]
    public void ExcessiveMessageNumber_IsRejected()
    {
        using var peers = new Peers();

        var message = Send(peers.Alice, "Hello");

        var modified = message with
        {
            Header = message.Header with
            {
                MessageNumber = 1000000
            }
        };

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(modified));

        Assert.Equal(
            "Hello",
            Receive(peers.Bob, message));
    }

    [Fact]
    public void OldChainMessages_ArriveAfterDhRotation()
    {
        using var peers = new Peers();

        var first = Send(peers.Alice, "Old 0");
        var delayed = Send(peers.Alice, "Old 1");

        Receive(peers.Bob, first);

        Receive(peers.Alice,
            Send(peers.Bob, "Reply"));

        var next = Send(peers.Alice, "New chain");

        Assert.NotEqual(
            first.Header.RatchetPublicKey,
            next.Header.RatchetPublicKey);

        Assert.Equal(
            "New chain",
            Receive(peers.Bob, next));

        Assert.Equal(
            "Old 1",
            Receive(peers.Bob, delayed));

        Assert.ThrowsAny<CryptographicException>(
            () => peers.Bob.Decrypt(delayed));
    }

    [Fact]
    public void DifferentSession_IsRejected()
    {
        using var peers = new Peers();
        using var other = new Peers();

        var message = Send(peers.Alice, "Hello");

        Assert.ThrowsAny<CryptographicException>(
            () => other.Bob.Decrypt(message));

        Assert.Equal(
            "Hello",
            Receive(peers.Bob, message));
    }

    [Fact]
    public void DisposedSession_CannotEncrypt()
    {
        using var peers = new Peers();

        peers.Alice.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => Send(peers.Alice, "Hello"));
    }
}
