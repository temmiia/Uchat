using UChat.Server.Services;

namespace UChat.Database.Tests;

public class UserPresenceTrackerTests
{
    [Fact]
    public async Task TrackConnection_FirstConnection_ReturnsTrue_AndUserIsOnline()
    {
        var tracker = new UserPresenceTracker();

        var isFirst = await tracker.TrackConnectionAsync("alice", "conn_1");

        Assert.True(isFirst);
        Assert.True(await tracker.IsUserOnlineAsync("alice"));
    }

    [Fact]
    public async Task TrackConnection_SecondConnection_ReturnsFalse_UserStaysOnline()
    {
        var tracker = new UserPresenceTracker();

        await tracker.TrackConnectionAsync("alice", "conn_1");
        var isFirstAgain = await tracker.TrackConnectionAsync("alice", "conn_2");

        Assert.False(isFirstAgain);
        Assert.True(await tracker.IsUserOnlineAsync("alice"));
    }

    [Fact]
    public async Task UntrackConnection_WhenMultipleConnections_ReturnsFalse_UserStaysOnline()
    {
        var tracker = new UserPresenceTracker();

        await tracker.TrackConnectionAsync("alice", "conn_1");
        await tracker.TrackConnectionAsync("alice", "conn_2");

        var isLast = await tracker.UntrackConnectionAsync("alice", "conn_1");

        Assert.False(isLast);
        Assert.True(await tracker.IsUserOnlineAsync("alice"));
    }

    [Fact]
    public async Task UntrackConnection_LastConnection_ReturnsTrue_UserBecomesOffline()
    {
        var tracker = new UserPresenceTracker();

        await tracker.TrackConnectionAsync("alice", "conn_1");
        var isLast = await tracker.UntrackConnectionAsync("alice", "conn_1");

        Assert.True(isLast);
        Assert.False(await tracker.IsUserOnlineAsync("alice"));
    }

    [Fact]
    public async Task IsUserOnline_IsCaseInsensitive()
    {
        var tracker = new UserPresenceTracker();

        await tracker.TrackConnectionAsync("Alice", "conn_1");

        Assert.True(await tracker.IsUserOnlineAsync("alice"));
        Assert.True(await tracker.IsUserOnlineAsync("ALICE"));
    }

    [Fact]
    public async Task GetOnlineUsers_ReturnsActiveUsers()
    {
        var tracker = new UserPresenceTracker();

        await tracker.TrackConnectionAsync("alice", "conn_1");
        await tracker.TrackConnectionAsync("bob", "conn_2");
        await tracker.TrackConnectionAsync("charlie", "conn_3");
        await tracker.UntrackConnectionAsync("bob", "conn_2");

        var onlineUsers = await tracker.GetOnlineUsersAsync();

        Assert.Equal(2, onlineUsers.Count);
        Assert.Contains("alice", onlineUsers);
        Assert.Contains("charlie", onlineUsers);
        Assert.DoesNotContain("bob", onlineUsers);
    }

    [Theory]
    [InlineData("", "conn_1")]
    [InlineData("   ", "conn_1")]
    [InlineData("alice", "")]
    [InlineData("alice", "   ")]
    public async Task TrackConnection_InvalidArguments_ThrowsArgumentException(string username, string connectionId)
    {
        var tracker = new UserPresenceTracker();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
        {
            await tracker.TrackConnectionAsync(username, connectionId);
        });
    }
}
