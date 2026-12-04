using UChat.Crypto.Identity;

namespace UChat.Crypto.Tests;

public sealed class DeviceAddressTests
{
    [Fact]
    public void Constructor_StoresAccountAndDevice()
    {
        var deviceId = Guid.NewGuid();

        var address = new DeviceAddress("alice", deviceId);

        Assert.Equal("alice", address.AccountId);
        Assert.Equal(deviceId, address.DeviceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_RejectsEmptyAccount(string accountId)
    {
        Assert.Throws<ArgumentException>(() =>
            new DeviceAddress(accountId, Guid.NewGuid()));
    }

    [Fact]
    public void Constructor_RejectsEmptyDeviceId()
    {
        Assert.Throws<ArgumentException>(() =>
            new DeviceAddress("alice", Guid.Empty));
    }

    [Fact]
    public void SameAccountAndDevice_AreEqual()
    {
        var deviceId = Guid.NewGuid();

        var first = new DeviceAddress("alice", deviceId);
        var second = new DeviceAddress("alice", deviceId);

        Assert.Equal(first, second);
    }

    [Fact]
    public void DifferentDevices_AreNotEqual()
    {
        var first = new DeviceAddress("alice", Guid.NewGuid());
        var second = new DeviceAddress("alice", Guid.NewGuid());

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void DifferentAccounts_AreNotEqual()
    {
        var deviceId = Guid.NewGuid();

        var first = new DeviceAddress("alice", deviceId);
        var second = new DeviceAddress("bob", deviceId);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ToString_ReturnsCanonicalAddress()
    {
        var deviceId = Guid.NewGuid();
        var address = new DeviceAddress("alice", deviceId);

        Assert.Equal($"alice:{deviceId:D}", address.ToString());
    }
}
