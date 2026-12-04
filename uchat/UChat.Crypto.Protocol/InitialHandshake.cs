namespace UChat.Crypto.Protocol;

public sealed record InitialHandshake(
    Guid SessionId,
    EncryptionDeviceResponse Sender,
    PreKeyBundleResponse Recipient,
    string EphemeralPublicKey,
    string Signature,
    int ProtocolVersion = 1);
