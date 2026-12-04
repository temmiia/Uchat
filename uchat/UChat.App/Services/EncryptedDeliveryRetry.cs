using System;
using System.Collections.Generic;

namespace UChat.App.Services;

public sealed class EncryptedDeliveryRetry
{
    private readonly Dictionary<Guid, RetryState> _states = new();

    private sealed record RetryState(
        int Attempts,
        DateTimeOffset NextAttemptUtc);

    public bool CanAttempt(
        Guid sessionId,
        DateTimeOffset now)
    {
        return !_states.TryGetValue(sessionId, out var state)
            || now >= state.NextAttemptUtc;
    }

    public TimeSpan RegisterFailure(
        Guid sessionId,
        DateTimeOffset now)
    {
        var attempts = _states.TryGetValue(sessionId, out var state)
            ? Math.Min(state.Attempts + 1, 7)
            : 1;

        var seconds = Math.Min(
            120,
            Math.Pow(2, attempts));

        var delay = TimeSpan.FromSeconds(seconds);

        _states[sessionId] = new RetryState(
            attempts,
            now.Add(delay));

        return delay;
    }

    public void RegisterSuccess(Guid sessionId)
    {
        _states.Remove(sessionId);
    }

    public void Reset()
    {
        _states.Clear();
    }
}
