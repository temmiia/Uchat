namespace UChat.Crypto.Identity;

public sealed record DeviceAddress
{
    public string AccountId { get; }

    public Guid DeviceId { get; }

    public DeviceAddress(
        string accountId,
        Guid deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException(
                "Device ID cannot be empty.",
                nameof(deviceId));
        }

        AccountId = accountId;
        DeviceId = deviceId;
    }

    public override string ToString()
    {
        return $"{AccountId}:{DeviceId:D}";
    }
}
