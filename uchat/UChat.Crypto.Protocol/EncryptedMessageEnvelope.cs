namespace UChat.Crypto.Protocol;

public sealed record RatchetHeader(
    Guid SessionId,
    string RatchetPublicKey,
    ulong PreviousChainLength,
    ulong MessageNumber,
    int ProtocolVersion = 1);

public sealed record EncryptedMessageEnvelope(
    Guid MessageId,
    RatchetHeader Header,
    string Ciphertext);
