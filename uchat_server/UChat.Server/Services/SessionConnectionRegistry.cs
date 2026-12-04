namespace UChat.Server.Services;

public sealed class SessionConnectionRegistry
{
    private readonly object _gate = new();

    private readonly Dictionary<string, ConnectionEntry>
        _connections = new();

    private sealed record ConnectionEntry(
        string AccountId,
        Guid SessionId,
        Action Abort);

    public void Register(
        string accountId,
        Guid sessionId,
        string connectionId,
        Action abort)
    {
        lock (_gate)
        {
            _connections[connectionId] =
                new ConnectionEntry(
                    accountId,
                    sessionId,
                    abort);
        }
    }

    public void Unregister(string connectionId)
    {
        lock (_gate)
        {
            _connections.Remove(connectionId);
        }
    }

    public void DisconnectSession(
        string accountId,
        Guid sessionId)
    {
        DisconnectWhere(x =>
            x.AccountId == accountId &&
            x.SessionId == sessionId);
    }

    public void DisconnectOthers(
        string accountId,
        Guid currentSessionId)
    {
        DisconnectWhere(x =>
            x.AccountId == accountId &&
            x.SessionId != currentSessionId);
    }

    private void DisconnectWhere(
        Func<ConnectionEntry, bool> predicate)
    {
        Action[] callbacks;

        lock (_gate)
        {
            var matches = _connections
                .Where(x => predicate(x.Value))
                .ToArray();

            callbacks = matches
                .Select(x => x.Value.Abort)
                .ToArray();

            foreach (var match in matches)
                _connections.Remove(match.Key);
        }

        foreach (var abort in callbacks)
            abort();
    }
}
