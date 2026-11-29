using System.Collections.Concurrent;

namespace UChat.Server.Services;

public sealed class UserPresenceTracker
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _onlineUsers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _lock = new();

    public Task<bool> TrackConnectionAsync(string username, string connectionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);

        var isFirstConnection = false;

        lock (_lock)
        {
            var connections = _onlineUsers.GetOrAdd(
                username,
                _ => new HashSet<string>(StringComparer.Ordinal));

            isFirstConnection = connections.Count == 0;
            connections.Add(connectionId);
        }

        return Task.FromResult(isFirstConnection);
    }

    public Task<bool> UntrackConnectionAsync(string username, string connectionId)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(connectionId))
        {
            return Task.FromResult(false);
        }

        var isLastConnection = false;

        lock (_lock)
        {
            if (_onlineUsers.TryGetValue(username, out var connections))
            {
                connections.Remove(connectionId);
                if (connections.Count == 0)
                {
                    _onlineUsers.TryRemove(username, out _);
                    isLastConnection = true;
                }
            }
        }

        return Task.FromResult(isLastConnection);
    }

    public Task<bool> IsUserOnlineAsync(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return Task.FromResult(false);
        }

        lock (_lock)
        {
            return Task.FromResult(
                _onlineUsers.TryGetValue(username, out var connections) && connections.Count > 0);
        }
    }

    public Task<IReadOnlyList<string>> GetOnlineUsersAsync()
    {
        lock (_lock)
        {
            IReadOnlyList<string> list = _onlineUsers.Keys.ToList();
            return Task.FromResult(list);
        }
    }
}
