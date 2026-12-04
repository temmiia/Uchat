using System.Text;

namespace UChat.Crypto.Protocol;

public static class KeySignaturePayload
{
    public const int ProtocolVersion = 1;

    public static byte[] ForDeviceAgreement(
        string accountId,
        Guid deviceId,
        ReadOnlySpan<byte> identityPublicKey,
        ReadOnlySpan<byte> agreementPublicKey)
    {
        ValidateAddress(accountId, deviceId);
        ValidatePublicKey(identityPublicKey);
        ValidatePublicKey(agreementPublicKey);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(
            stream, Encoding.UTF8, leaveOpen: true);

        writer.Write("UChat.DeviceAgreement.v1");
        writer.Write(ProtocolVersion);
        writer.Write(accountId);
        writer.Write(deviceId.ToString("N"));
        writer.Write(identityPublicKey);
        writer.Write(agreementPublicKey);

        writer.Flush();

        return stream.ToArray();
    }

    public static byte[] ForPreKey(
        string accountId,
        Guid deviceId,
        Guid keyId,
        ReadOnlySpan<byte> publicKey,
        bool isOneTime,
        DateTime expiresAtUtc)
    {
        ValidateAddress(accountId, deviceId);
        ValidatePublicKey(publicKey);

        if (keyId == Guid.Empty)
            throw new ArgumentException(
                "Invalid key ID.", nameof(keyId));

        if (expiresAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException(
                "Expiration must be UTC.",
                nameof(expiresAtUtc));

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(
            stream, Encoding.UTF8, leaveOpen: true);

        writer.Write("UChat.PreKey.v1");
        writer.Write(ProtocolVersion);
        writer.Write(accountId);
        writer.Write(deviceId.ToString("N"));
        writer.Write(keyId.ToString("N"));
        writer.Write(publicKey);
        writer.Write(isOneTime);
        writer.Write(expiresAtUtc.Ticks);

        writer.Flush();

        return stream.ToArray();
    }

    private static void ValidateAddress(
        string accountId,
        Guid deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            accountId);

        if (accountId.Length > 128)
            throw new ArgumentException(
                "Account ID is too long.");

        if (deviceId == Guid.Empty)
            throw new ArgumentException(
                "Invalid device ID.");
    }

    private static void ValidatePublicKey(
        ReadOnlySpan<byte> key)
    {
        if (key.Length != 32)
            throw new ArgumentException(
                "Public key must contain 32 bytes.");
    }
}
