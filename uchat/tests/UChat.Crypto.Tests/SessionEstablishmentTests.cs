using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.Crypto.Tests;

public sealed partial class InitialKeyAgreementTests
{
    private static (
        DoubleRatchetSession Session,
        InitialEncryptedMessage Message) Start(
            Exchange exchange,
            string text = "Hello Bob")
    {
        return SessionEstablishment.Initiate(
            exchange.Alice,
            exchange.Sender,
            exchange.Bob.Address,
            exchange.Bundle,
            exchange.Bundle.Device.IdentityPublicKey,
            Encoding.UTF8.GetBytes(text));
    }

    private static (
        DoubleRatchetSession Session,
        byte[] Plaintext) Accept(
            Exchange exchange,
            InitialEncryptedMessage message)
    {
        return SessionEstablishment.Accept(
            exchange.Bob,
            exchange.Alice.Address,
            exchange.Sender.IdentityPublicKey,
            message,
            exchange.SignedPrivate,
            exchange.OneTimePrivate,
            DateTime.UtcNow);
    }

    [Fact]
    public async Task Establishment_FirstMessageIsDecrypted()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var received = Accept(exchange, sent.Message);

        using var bob = received.Session;

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(received.Plaintext));

        Assert.Equal(alice.SessionId, bob.SessionId);
    }

    [Fact]
    public async Task Establishment_RecipientCanReply()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var received = Accept(exchange, sent.Message);

        using var bob = received.Session;

        var reply = bob.Encrypt(
            Encoding.UTF8.GetBytes("Hello Alice"));

        Assert.Equal(
            "Hello Alice",
            Encoding.UTF8.GetString(
                alice.Decrypt(reply)));
    }

    [Fact]
    public async Task Establishment_Exchange100Messages()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var received = Accept(exchange, sent.Message);

        using var bob = received.Session;

        for (var i = 0; i < 100; i++)
        {
            var sender = i % 2 == 0 ? alice : bob;
            var receiver = i % 2 == 0 ? bob : alice;

            var plaintext =
                Encoding.UTF8.GetBytes($"Message {i}");

            var encrypted = sender.Encrypt(plaintext);

            Assert.Equal(
                plaintext,
                receiver.Decrypt(encrypted));
        }
    }

    [Fact]
    public async Task Establishment_WrongRecipientIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        Assert.ThrowsAny<CryptographicException>(
            () => SessionEstablishment.Initiate(
                exchange.Alice,
                exchange.Sender,
                new DeviceAddress(
                    "another-account",
                    Guid.NewGuid()),
                exchange.Bundle,
                exchange.Bundle.Device.IdentityPublicKey,
                new byte[] { 1 }));
    }

    [Fact]
    public async Task Establishment_UntrustedRecipientIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var wrongIdentity = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32));

        Assert.ThrowsAny<CryptographicException>(
            () => SessionEstablishment.Initiate(
                exchange.Alice,
                exchange.Sender,
                exchange.Bob.Address,
                exchange.Bundle,
                wrongIdentity,
                new byte[] { 1 }));
    }

    [Fact]
    public async Task Establishment_UntrustedSenderIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        Assert.ThrowsAny<CryptographicException>(
            () => SessionEstablishment.Accept(
                exchange.Bob,
                exchange.Alice.Address,
                Convert.ToBase64String(
                    RandomNumberGenerator.GetBytes(32)),
                sent.Message,
                exchange.SignedPrivate,
                exchange.OneTimePrivate,
                DateTime.UtcNow));
    }

    [Fact]
    public async Task Establishment_TamperedSignatureIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var signature = Convert.FromBase64String(
            sent.Message.Handshake.Signature);

        signature[0] ^= 1;

        var modified = sent.Message with
        {
            Handshake = sent.Message.Handshake with
            {
                Signature =
                    Convert.ToBase64String(signature)
            }
        };

        Assert.ThrowsAny<CryptographicException>(
            () => Accept(exchange, modified));
    }

    [Fact]
    public async Task Establishment_TamperedCiphertextIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var ciphertext = Convert.FromBase64String(
            sent.Message.Message.Ciphertext);

        ciphertext[^1] ^= 1;

        var modified = sent.Message with
        {
            Message = sent.Message.Message with
            {
                Ciphertext =
                    Convert.ToBase64String(ciphertext)
            }
        };

        Assert.ThrowsAny<CryptographicException>(
            () => Accept(exchange, modified));

        var received = Accept(exchange, sent.Message);

        using var bob = received.Session;

        Assert.Equal(
            "Hello Bob",
            Encoding.UTF8.GetString(received.Plaintext));
    }

    [Fact]
    public async Task Establishment_WrongPrivatePreKeyIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var wrongKey =
            RandomNumberGenerator.GetBytes(32);

        try
        {
            Assert.ThrowsAny<CryptographicException>(
                () => SessionEstablishment.Accept(
                    exchange.Bob,
                    exchange.Alice.Address,
                    exchange.Sender.IdentityPublicKey,
                    sent.Message,
                    exchange.SignedPrivate,
                    wrongKey,
                    DateTime.UtcNow));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrongKey);
        }
    }

    [Fact]
    public async Task Establishment_ChangedSessionIdIsRejected()
    {
        using var exchange = await CreateExchangeAsync();

        var sent = Start(exchange);

        using var alice = sent.Session;

        var modified = sent.Message with
        {
            Handshake = sent.Message.Handshake with
            {
                SessionId = Guid.NewGuid()
            }
        };

        Assert.ThrowsAny<CryptographicException>(
            () => Accept(exchange, modified));
    }
}
