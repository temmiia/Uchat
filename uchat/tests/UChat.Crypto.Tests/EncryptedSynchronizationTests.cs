using System.Security.Cryptography;
using UChat.Crypto.Protocol;
using Xunit;

namespace UChat.Crypto.Tests;

public sealed class EncryptedSynchronizationTests
{
    private static EncryptedChatContent Create()
    {
        return new EncryptedChatContent(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "alice",
            Guid.NewGuid(),
            "bob",
            Guid.NewGuid(),
            "Hello",
            Version: 3,
            DeliveryAccountId: "alice");
    }

    [Fact]
    public void OwnDeviceSyncRoundTrip()
    {
        var content = Create();

        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    [Fact]
    public void RecipientDeviceRoundTrip()
    {
        var content = Create() with
        {
            DeliveryAccountId = "bob"
        };

        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    [Fact]
    public void ForeignDeliveryAccountRejected()
    {
        var content = Create() with
        {
            DeliveryAccountId = "mallory"
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }

    [Fact]
    public void MissingDeliveryAccountRejected()
    {
        var content = Create() with
        {
            DeliveryAccountId = null
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }

    [Fact]
    public void EmptyDeliveryAccountRejected()
    {
        var content = Create() with
        {
            DeliveryAccountId = ""
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }

    [Fact]
    public void LegacyMessageCannotContainSyncAddress()
    {
        var content = Create() with
        {
            Version = 1
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }

    [Fact]
    public void LegacyMessageStillSupported()
    {
        var content = Create() with
        {
            Version = 1,
            DeliveryAccountId = null
        };

        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    [Fact]
    public void SynchronizedEditRoundTrip()
    {
        var content = Create() with
        {
            Operation = EncryptedChatOperation.Edit,
            TargetMessageId = Guid.NewGuid(),
            Revision = 1,
            Text = "Edited"
        };

        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    [Fact]
    public void SynchronizedDeleteRoundTrip()
    {
        var content = Create() with
        {
            Operation = EncryptedChatOperation.Delete,
            TargetMessageId = Guid.NewGuid(),
            Revision = 2,
            Text = ""
        };

        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    [Fact]
    public void SynchronizedEditWithoutTargetRejected()
    {
        var content = Create() with
        {
            Operation = EncryptedChatOperation.Edit,
            Revision = 1
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }
}
