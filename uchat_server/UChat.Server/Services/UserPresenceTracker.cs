using System.Collections.Concurrent;

namespace UChat.Server.Services;

public sealed record UserPresenceSnapshot(
    string Username,
    bool IsOnline,
    DateTime? LastSeenAtUtc);

public sealed class UserPresenceTracker
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _onlineUsers =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, DateTime> _lastSeenByUsername =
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
            _lastSeenByUsername[username] = DateTime.UtcNow;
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
                    _lastSeenByUsername[username] = DateTime.UtcNow;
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

    public DateTime? GetLastSeenAtUtc(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        lock (_lock)
        {
            if (_onlineUsers.TryGetValue(username, out var connections) && connections.Count > 0)
            {
                return DateTime.UtcNow;
            }

            return _lastSeenByUsername.TryGetValue(username, out var lastSeen)
                ? lastSeen
                : null;
        }
    }

    public Task<IReadOnlyList<UserPresenceSnapshot>> GetPresenceSnapshotsAsync()
    {
        lock (_lock)
        {
            var usernames = new HashSet<string>(_onlineUsers.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var key in _lastSeenByUsername.Keys)
            {
                usernames.Add(key);
            }

            IReadOnlyList<UserPresenceSnapshot> result = usernames
                .Select(u =>
                {
                    var online = _onlineUsers.TryGetValue(u, out var conns) && conns.Count > 0;
                    _lastSeenByUsername.TryGetValue(u, out var seen);
                    return new UserPresenceSnapshot(u, online, online ? DateTime.UtcNow : (seen == default ? null : seen));
                })
                .ToList();

            return Task.FromResult(result);
        }
    }
}
