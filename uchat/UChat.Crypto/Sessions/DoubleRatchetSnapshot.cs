namespace UChat.Crypto.Sessions;

internal sealed record SkippedMessageKey(
    string RatchetPublicKey,
    ulong MessageNumber,
    byte[] MessageKey);

internal sealed record DoubleRatchetSnapshot(
    int Version,
    Guid SessionId,
    byte[] Transcript,
    byte[] Root,
    byte[] LocalPrivate,
    byte[]? RemotePublic,
    byte[]? SendingChain,
    byte[]? ReceivingChain,
    ulong Ns,
    ulong Nr,
    ulong Pn,
    SkippedMessageKey[] Skipped);
