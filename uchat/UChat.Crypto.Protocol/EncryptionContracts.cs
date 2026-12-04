namespace UChat.Crypto.Protocol;

public sealed record RegisterEncryptionDeviceRequest(
    Guid DeviceId,
    string DeviceName,
    string IdentityPublicKey,
    string AgreementPublicKey,
    string AgreementSignature,
    int ProtocolVersion = 1);

public sealed record EncryptionDeviceResponse(
    string AccountId,
    Guid DeviceId,
    string DeviceName,
    string IdentityPublicKey,
    string AgreementPublicKey,
    string AgreementSignature,
    int ProtocolVersion,
    DateTime CreatedAtUtc);

public sealed record PublishPreKeyRequest(
    Guid KeyId,
    string PublicKey,
    string Signature,
    bool IsOneTime,
    DateTime ExpiresAtUtc);

public sealed record PublishPreKeysRequest(
    PublishPreKeyRequest[] Keys);

public sealed record PreKeyResponse(
    Guid KeyId,
    string PublicKey,
    string Signature,
    bool IsOneTime,
    DateTime ExpiresAtUtc);

public sealed record PreKeyBundleResponse(
    EncryptionDeviceResponse Device,
    PreKeyResponse SignedPreKey,
    PreKeyResponse? OneTimePreKey);

public sealed record PreKeyStatusResponse(
    int SignedPreKeys,
    int AvailableOneTimePreKeys);
