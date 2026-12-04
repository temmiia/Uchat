namespace UChat.Crypto.Protocol;

public sealed record InitialEncryptedMessage(
    InitialHandshake Handshake,
    EncryptedMessageEnvelope Message);
