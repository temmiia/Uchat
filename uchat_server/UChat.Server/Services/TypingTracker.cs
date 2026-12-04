using System.Collections.Concurrent;

namespace UChat.Server.Services;

public sealed class TypingTracker
{
    private readonly ConcurrentDictionary<string, HashSet<Guid>> _activeTypingByConnection =
        new(StringComparer.Ordinal);

    private readonly object _lock = new();

    public void SetTyping(string connectionId, Guid conversationId, bool isTyping)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || conversationId == Guid.Empty)
        {
            return;
        }

        lock (_lock)
        {
            if (isTyping)
            {
                var set = _activeTypingByConnection.GetOrAdd(
                    connectionId,
                    _ => new HashSet<Guid>());
                set.Add(conversationId);
            }
            else if (_activeTypingByConnection.TryGetValue(connectionId, out var set))
            {
                set.Remove(conversationId);
                if (set.Count == 0)
                {
                    _activeTypingByConnection.TryRemove(connectionId, out _);
                }
            }
        }
    }

    public IReadOnlyList<Guid> ClearConnection(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId))
        {
            return Array.Empty<Guid>();
        }

        lock (_lock)
        {
            if (_activeTypingByConnection.TryRemove(connectionId, out var set))
            {
                return set.ToList();
            }

            return Array.Empty<Guid>();
        }
    }
}
