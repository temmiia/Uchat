using System.Security.Cryptography;
using System.Text.Json;

namespace UChat.Crypto.Sessions;

public sealed partial class DoubleRatchetSession
{
    public Guid SessionId => _sessionId;

    public byte[] ExportState()
    {
        lock (_gate)
        {
            EnsureActive();

            var snapshot = new DoubleRatchetSnapshot(
                1,
                _sessionId,
                _transcript,
                _state.Root,
                _state.LocalPrivate,
                _state.RemotePublic,
                _state.SendingChain,
                _state.ReceivingChain,
                _state.Ns,
                _state.Nr,
                _state.Pn,
                _state.Skipped.Select(x =>
                    new SkippedMessageKey(
                        x.Key.Key,
                        x.Key.Number,
                        x.Value))
                    .ToArray());

            return JsonSerializer.SerializeToUtf8Bytes(
                snapshot);
        }
    }

    public static DoubleRatchetSession Restore(
        ReadOnlySpan<byte> serialized,
        Guid expectedSessionId)
    {
        if (serialized.IsEmpty ||
            serialized.Length > 512 * 1024)
        {
            throw new CryptographicException(
                "Invalid session state size.");
        }

        DoubleRatchetSnapshot? snapshot = null;
        State? state = null;

        try
        {
            snapshot = JsonSerializer
                .Deserialize<DoubleRatchetSnapshot>(
                    serialized)
                ?? throw new CryptographicException(
                    "Missing session state.");

            ValidateSnapshot(
                snapshot, expectedSessionId);

            state = new State
            {
                Root = snapshot.Root.ToArray(),

                LocalPrivate =
                    snapshot.LocalPrivate.ToArray(),

                RemotePublic =
                    snapshot.RemotePublic?.ToArray(),

                SendingChain =
                    snapshot.SendingChain?.ToArray(),

                ReceivingChain =
                    snapshot.ReceivingChain?.ToArray(),

                Ns = snapshot.Ns,
                Nr = snapshot.Nr,
                Pn = snapshot.Pn
            };

            foreach (var skipped in snapshot.Skipped)
            {
                var id = (
                    skipped.RatchetPublicKey,
                    skipped.MessageNumber);

                if (state.Skipped.ContainsKey(id))
                    throw new CryptographicException(
                        "Duplicate skipped message key.");

                state.Skipped.Add(
                    id, skipped.MessageKey.ToArray());
            }

            var session = new DoubleRatchetSession(
                snapshot.SessionId,
                snapshot.Transcript,
                state);

            state = null;

            return session;
        }
        catch (JsonException ex)
        {
            throw new CryptographicException(
                "Invalid serialized session.", ex);
        }
        finally
        {
            state?.Dispose();

            if (snapshot is not null)
            {
                Wipe(snapshot.Root);
                Wipe(snapshot.LocalPrivate);
                Wipe(snapshot.SendingChain);
                Wipe(snapshot.ReceivingChain);

                if (snapshot.Skipped is not null)
                {
                    foreach (var skipped in snapshot.Skipped)
                        Wipe(skipped?.MessageKey);
                }
            }
        }
    }

    private static void ValidateSnapshot(
        DoubleRatchetSnapshot snapshot,
        Guid expectedSessionId)
    {
        if (snapshot.Version != 1 ||
            snapshot.SessionId == Guid.Empty ||
            snapshot.SessionId != expectedSessionId ||
            snapshot.Root?.Length != 32 ||
            snapshot.LocalPrivate?.Length != 32 ||
            snapshot.Transcript?.Length != 32 ||
            snapshot.Skipped is null ||
            snapshot.Skipped.Length > MaxSkippedKeys)
        {
            throw new CryptographicException(
                "Invalid session snapshot.");
        }

        ValidateOptionalKey(snapshot.RemotePublic);
        ValidateOptionalKey(snapshot.SendingChain);
        ValidateOptionalKey(snapshot.ReceivingChain);

        if ((snapshot.SendingChain is null &&
                snapshot.Ns != 0) ||
            (snapshot.ReceivingChain is null &&
                snapshot.Nr != 0) ||
            (snapshot.RemotePublic is null &&
                (snapshot.SendingChain is not null ||
                 snapshot.ReceivingChain is not null)))
        {
            throw new CryptographicException(
                "Inconsistent session state.");
        }

        foreach (var skipped in snapshot.Skipped)
        {
            if (skipped is null ||
                skipped.MessageKey?.Length != 32 ||
                skipped.MessageNumber == ulong.MaxValue ||
                string.IsNullOrWhiteSpace(
                    skipped.RatchetPublicKey) ||
                skipped.RatchetPublicKey.Length != 44)
            {
                throw new CryptographicException(
                    "Invalid skipped message key.");
            }

            var publicKey = new byte[32];

            if (!Convert.TryFromBase64String(
                    skipped.RatchetPublicKey,
                    publicKey,
                    out var written) ||
                written != 32 ||
                Convert.ToBase64String(publicKey) !=
                    skipped.RatchetPublicKey)
            {
                throw new CryptographicException(
                    "Invalid skipped ratchet key.");
            }
        }
    }

    private static void ValidateOptionalKey(byte[]? key)
    {
        if (key is not null && key.Length != 32)
            throw new CryptographicException(
                "Invalid snapshot key.");
    }
}
