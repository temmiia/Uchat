namespace UChat.Crypto.Identity;

public sealed record PublicDeviceIdentity(
    DeviceAddress Address,
    string AlgorithmId,
    string PublicKey);
