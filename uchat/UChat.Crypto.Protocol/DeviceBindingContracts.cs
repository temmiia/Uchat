namespace UChat.Crypto.Protocol;

public sealed record DeviceBindingChallenge(
    Guid ChallengeId,
    Guid SessionId,
    Guid DeviceId,
    string AccountId,
    string Nonce,
    DateTime ExpiresAtUtc);

public sealed record DeviceBindingRequest(
    Guid ChallengeId,
    string Signature);

public static class DeviceBindingPayload
{
    public static byte[] Create(DeviceBindingChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write("UChat.DeviceBinding.v1");
        writer.Write(challenge.ChallengeId.ToString("N"));
        writer.Write(challenge.SessionId.ToString("N"));
        writer.Write(challenge.DeviceId.ToString("N"));
        writer.Write(challenge.AccountId);
        writer.Write(challenge.Nonce);
        writer.Write(challenge.ExpiresAtUtc.Ticks);
        writer.Flush();

        return stream.ToArray();
    }
}
