using System.Security.Cryptography;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Sessions;

public sealed partial class DoubleRatchetSession : IDisposable
{
    private const int MaxSkippedKeys = 1000;
    private const int MaxPlaintextSize = 1024 * 1024;

    private readonly object _gate = new();

    private readonly Guid _sessionId;
    private readonly byte[] _transcript;

    private State _state;
    private bool _disposed;

    private sealed class State : IDisposable
    {
        public byte[] Root = [];
        public byte[] LocalPrivate = [];
        public byte[]? RemotePublic;

        public byte[]? SendingChain;
        public byte[]? ReceivingChain;

        public ulong Ns;
        public ulong Nr;
        public ulong Pn;

        public Dictionary<(string Key, ulong Number), byte[]>
            Skipped = new();

        public State Clone()
        {
            var copy = new State
            {
                Root = Root.ToArray(),
                LocalPrivate = LocalPrivate.ToArray(),
                RemotePublic = RemotePublic?.ToArray(),
                SendingChain = SendingChain?.ToArray(),
                ReceivingChain = ReceivingChain?.ToArray(),
                Ns = Ns,
                Nr = Nr,
                Pn = Pn
            };

            foreach (var item in Skipped)
                copy.Skipped.Add(
                    item.Key, item.Value.ToArray());

            return copy;
        }

        public void Dispose()
        {
            Wipe(Root);
            Wipe(LocalPrivate);
            Wipe(SendingChain);
            Wipe(ReceivingChain);

            foreach (var key in Skipped.Values)
                Wipe(key);

            Skipped.Clear();
        }
    }

    private DoubleRatchetSession(
        Guid sessionId,
        ReadOnlySpan<byte> transcript,
        State state)
    {
        _sessionId = sessionId;
        _transcript = transcript.ToArray();
        _state = state;
    }

    public static DoubleRatchetSession CreateInitiator(
        Guid sessionId,
        ReadOnlySpan<byte> rootKey,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> remoteRatchetPublic)
    {
        ValidateInitialization(
            sessionId, rootKey, transcript,
            remoteRatchetPublic);

        var state = new State
        {
            Root = rootKey.ToArray(),
            LocalPrivate =
                X25519KeyAgreement.GeneratePrivateKey(),
            RemotePublic = remoteRatchetPublic.ToArray()
        };

        try
        {
            AdvanceRoot(state, sending: true);

            return new DoubleRatchetSession(
                sessionId, transcript, state);
        }
        catch
        {
            state.Dispose();
            throw;
        }
    }

    public static DoubleRatchetSession CreateResponder(
        Guid sessionId,
        ReadOnlySpan<byte> rootKey,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> localRatchetPrivate)
    {
        ValidateInitialization(
            sessionId, rootKey, transcript,
            localRatchetPrivate);

        return new DoubleRatchetSession(
            sessionId,
            transcript,
            new State
            {
                Root = rootKey.ToArray(),
                LocalPrivate =
                    localRatchetPrivate.ToArray()
            });
    }

    public EncryptedMessageEnvelope Encrypt(
        ReadOnlySpan<byte> plaintext)
    {
        lock (_gate)
        {
            EnsureActive();

            if (plaintext.Length > MaxPlaintextSize)
                throw new CryptographicException(
                    "Message is too large.");

            var candidate = _state.Clone();

            try
            {
                if (candidate.SendingChain is null)
                    throw new CryptographicException(
                        "Sending chain is not initialized.");

                if (candidate.Ns == ulong.MaxValue)
                    throw new CryptographicException(
                        "Sending counter exhausted.");

                var header = new RatchetHeader(
                    _sessionId,
                    Convert.ToBase64String(
                        X25519KeyAgreement.GetPublicKey(
                            candidate.LocalPrivate)),
                    candidate.Pn,
                    candidate.Ns);

                var messageId = Guid.NewGuid();

                var aad = RatchetAssociatedData.Encode(
                    header, messageId, _transcript);

                var step = ChainKeyRatchet.Advance(
                    candidate.SendingChain);

                Wipe(candidate.SendingChain);

                candidate.SendingChain =
                    step.NextChainKey;

                candidate.Ns++;

                try
                {
                    var encrypted =
                        AuthenticatedEncryption.Encrypt(
                            step.MessageKey,
                            plaintext,
                            aad);

                    var envelope =
                        new EncryptedMessageEnvelope(
                            messageId,
                            header,
                            Convert.ToBase64String(
                                encrypted));

                    Commit(candidate);

                    return envelope;
                }
                finally
                {
                    Wipe(step.MessageKey);
                }
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
    }

    public byte[] Decrypt(
        EncryptedMessageEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        lock (_gate)
        {
            EnsureActive();

            var header = envelope.Header;

            if (header is null ||
                header.SessionId != _sessionId ||
                header.MessageNumber == ulong.MaxValue)
            {
                throw new CryptographicException(
                    "Invalid message session or counter.");
            }

            var aad = RatchetAssociatedData.Encode(
                header,
                envelope.MessageId,
                _transcript);

            var remote = Convert.FromBase64String(
                header.RatchetPublicKey);

            var encrypted = DecodeCiphertext(
                envelope.Ciphertext);

            var candidate = _state.Clone();

            try
            {
                var skippedId = (
                    header.RatchetPublicKey,
                    header.MessageNumber);

                if (candidate.Skipped.Remove(
                        skippedId,
                        out var skippedKey))
                {
                    try
                    {
                        var plaintext =
                            AuthenticatedEncryption.Decrypt(
                                skippedKey,
                                encrypted,
                                aad);

                        Commit(candidate);

                        return plaintext;
                    }
                    finally
                    {
                        Wipe(skippedKey);
                    }
                }

                if (candidate.RemotePublic is null ||
                    !candidate.RemotePublic
                        .SequenceEqual(remote))
                {
                    SkipUntil(
                        candidate,
                        header.PreviousChainLength);

                    AdvanceDh(candidate, remote);
                }

                if (header.MessageNumber < candidate.Nr)
                    throw new CryptographicException(
                        "Duplicate or expired message.");

                SkipUntil(
                    candidate,
                    header.MessageNumber);

                if (candidate.ReceivingChain is null)
                    throw new CryptographicException(
                        "Receiving chain is missing.");

                var step = ChainKeyRatchet.Advance(
                    candidate.ReceivingChain);

                Wipe(candidate.ReceivingChain);

                candidate.ReceivingChain =
                    step.NextChainKey;

                candidate.Nr++;

                try
                {
                    var plaintext =
                        AuthenticatedEncryption.Decrypt(
                            step.MessageKey,
                            encrypted,
                            aad);

                    Commit(candidate);

                    return plaintext;
                }
                finally
                {
                    Wipe(step.MessageKey);
                }
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
    }

    private static void AdvanceDh(
        State state,
        byte[] remote)
    {
        state.Pn = state.Ns;
        state.Ns = 0;
        state.Nr = 0;

        state.RemotePublic = remote.ToArray();

        AdvanceRoot(state, sending: false);

        var newPrivate =
            X25519KeyAgreement.GeneratePrivateKey();

        Wipe(state.LocalPrivate);

        state.LocalPrivate = newPrivate;

        AdvanceRoot(state, sending: true);
    }

    private static void AdvanceRoot(
        State state,
        bool sending)
    {
        if (state.RemotePublic is null)
            throw new CryptographicException(
                "Remote ratchet key is missing.");

        var step = RootKeyRatchet.Advance(
            state.Root,
            state.LocalPrivate,
            state.RemotePublic);

        Wipe(state.Root);

        state.Root = step.RootKey;

        if (sending)
        {
            Wipe(state.SendingChain);
            state.SendingChain = step.ChainKey;
        }
        else
        {
            Wipe(state.ReceivingChain);
            state.ReceivingChain = step.ChainKey;
        }
    }

    private static void SkipUntil(
        State state,
        ulong until)
    {
        if (until <= state.Nr)
            return;

        if (until - state.Nr >
            (ulong)(MaxSkippedKeys - state.Skipped.Count))
        {
            throw new CryptographicException(
                "Skipped message limit exceeded.");
        }

        if (state.ReceivingChain is null ||
            state.RemotePublic is null)
        {
            throw new CryptographicException(
                "Cannot skip an uninitialized chain.");
        }

        var publicKey = Convert.ToBase64String(
            state.RemotePublic);

        while (state.Nr < until)
        {
            var step = ChainKeyRatchet.Advance(
                state.ReceivingChain);

            Wipe(state.ReceivingChain);

            state.ReceivingChain = step.NextChainKey;

            state.Skipped.Add(
                (publicKey, state.Nr),
                step.MessageKey);

            state.Nr++;
        }
    }

    private static byte[] DecodeCiphertext(string value)
    {
        const int maxEncryptedSize =
            MaxPlaintextSize + 28;

        const int maxBase64Size =
            ((maxEncryptedSize + 2) / 3) * 4;

        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > maxBase64Size)
        {
            throw new CryptographicException(
                "Invalid ciphertext size.");
        }

        byte[] data;

        try
        {
            data = Convert.FromBase64String(value);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException(
                "Invalid ciphertext encoding.", ex);
        }

        if (data.Length < 28 ||
            data.Length > maxEncryptedSize ||
            Convert.ToBase64String(data) != value)
        {
            throw new CryptographicException(
                "Invalid ciphertext.");
        }

        return data;
    }

    private void Commit(State candidate)
    {
        var previous = _state;

        _state = candidate;

        previous.Dispose();
    }

    private static void ValidateInitialization(
        Guid sessionId,
        ReadOnlySpan<byte> root,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> ratchetKey)
    {
        if (sessionId == Guid.Empty ||
            root.Length != 32 ||
            transcript.Length != 32 ||
            ratchetKey.Length != 32)
        {
            throw new CryptographicException(
                "Invalid session initialization.");
        }
    }

    private static void Wipe(byte[]? value)
    {
        if (value is not null)
            CryptographicOperations.ZeroMemory(value);
    }

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(
            _disposed, this);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;

            _state.Dispose();

            Wipe(_transcript);
        }
    }
}

