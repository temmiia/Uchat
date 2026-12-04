using System;
using UChat.App.Services;
using Xunit;

namespace UChat.App.Tests;

public sealed class EncryptedDeliveryRetryTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.UnixEpoch;

    [Fact]
    public void NewSession_CanAttempt()
    {
        var retry = new EncryptedDeliveryRetry();

        Assert.True(retry.CanAttempt(Guid.NewGuid(), Now));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 32)]
    [InlineData(6, 64)]
    [InlineData(20, 120)]
    public void Failure_IncreasesDelay(
        int attempts,
        int expectedSeconds)
    {
        var retry = new EncryptedDeliveryRetry();
        var id = Guid.NewGuid();
        var delay = TimeSpan.Zero;

        for (var i = 0; i < attempts; i++)
            delay = retry.RegisterFailure(id, Now);

        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            delay);
    }

    [Fact]
    public void Failure_BlocksOnlyAffectedSession()
    {
        var retry = new EncryptedDeliveryRetry();

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        retry.RegisterFailure(first, Now);

        Assert.False(retry.CanAttempt(first, Now));
        Assert.True(retry.CanAttempt(second, Now));

        Assert.True(retry.CanAttempt(
            first, Now.AddSeconds(2)));
    }

    [Fact]
    public void Success_ResetsBackoff()
    {
        var retry = new EncryptedDeliveryRetry();
        var id = Guid.NewGuid();

        retry.RegisterFailure(id, Now);
        retry.RegisterFailure(id, Now);
        retry.RegisterSuccess(id);

        Assert.True(retry.CanAttempt(id, Now));

        Assert.Equal(
            TimeSpan.FromSeconds(2),
            retry.RegisterFailure(id, Now));
    }
}
