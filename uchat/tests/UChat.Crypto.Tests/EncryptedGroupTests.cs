using System;
using System.Security.Cryptography;
using UChat.Crypto.Protocol;
using Xunit;

namespace UChat.Crypto.Tests;

public sealed class EncryptedGroupTests
{
    private static EncryptedChatContent Create()
    {
        var groupId = Guid.NewGuid();

        return new EncryptedChatContent(
            groupId,
            Guid.NewGuid(),
            "alice",
            Guid.NewGuid(),
            groupId.ToString("D"),
            Guid.NewGuid(),
            "Group message",
            Version: 4,
            DeliveryAccountId: "bob");
    }

    private static void RoundTrip(
        EncryptedChatContent content)
    {
        Assert.Equal(content,
            EncryptedChatContentCodec.Decode(
                EncryptedChatContentCodec.Encode(content)));
    }

    private static void Reject(
        EncryptedChatContent content)
    {
        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(content));
    }

    [Fact]
    public void GroupMessageRoundTrip()
    {
        RoundTrip(Create());
    }

    [Fact]
    public void GroupOwnDeviceSyncRoundTrip()
    {
        RoundTrip(Create() with
        {
            DeliveryAccountId = "alice"
        });
    }

    [Fact]
    public void GroupEditRoundTrip()
    {
        RoundTrip(Create() with
        {
            Operation = EncryptedChatOperation.Edit,
            TargetMessageId = Guid.NewGuid(),
            Revision = 1,
            Text = "Edited group message"
        });
    }

    [Fact]
    public void GroupDeleteRoundTrip()
    {
        RoundTrip(Create() with
        {
            Operation = EncryptedChatOperation.Delete,
            TargetMessageId = Guid.NewGuid(),
            Revision = 2,
            Text = ""
        });
    }

    [Fact]
    public void GroupAddressMismatchRejected()
    {
        Reject(Create() with
        {
            RecipientAccountId = Guid.NewGuid().ToString("D")
        });
    }

    [Fact]
    public void MissingDeliveryAccountRejected()
    {
        Reject(Create() with
        {
            DeliveryAccountId = null
        });
    }

    [Fact]
    public void OversizedDeliveryAccountRejected()
    {
        Reject(Create() with
        {
            DeliveryAccountId = new string('a', 129)
        });
    }

    [Fact]
    public void DeliveryToSameDeviceRejected()
    {
        var content = Create();

        Reject(content with
        {
            RecipientDeviceId = content.SenderDeviceId
        });
    }
}
