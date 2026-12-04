using UChat.Crypto.Protocol;
using System;
using System.Threading.Tasks;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    private async Task SendEncryptedTextAsync(
        Guid conversationId,
        string? username,
        string content,
        EncryptedChatOperation operation =
            EncryptedChatOperation.Message,
        Guid? targetMessageId = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException(
                "Encryption unavailable.");

        var service = _encryptedChat
            ?? throw new InvalidOperationException(
                "Encryption is not ready.");

        var ct = _encryptionLifetime.Token;

        if (string.IsNullOrWhiteSpace(username))
            throw new InvalidOperationException(
                "Recipient username is missing.");

        var profile = await _usersApi.GetUserProfileAsync(
            username, ct);

        if (profile is null)
            throw new InvalidOperationException(
                "Recipient unavailable.");

        var devices = await service.GetDevicesAsync(
            profile.AccountId, ct);

        foreach (var registeredDevice in devices)
        {
            var deviceTrust = await service.CheckTrustAsync(
                registeredDevice, ct);

            Console.WriteLine(
                $"Device: {registeredDevice.DeviceId} | " +
                $"{registeredDevice.DeviceName} | " +
                $"Trust: {deviceTrust}");
        }

        var trustedDevices =
            new System.Collections.Generic.List<
                UChat.Crypto.Protocol.EncryptionDeviceResponse>();

        foreach (var candidate in devices)
        {
            var candidateTrust =
                await service.CheckTrustAsync(candidate, ct);

            if (candidateTrust ==
                UChat.Crypto.Identity.IdentityTrustStatus.Trusted)
            {
                trustedDevices.Add(candidate);
            }
        }

        if (trustedDevices.Count != 1)
            throw new InvalidOperationException(
                $"Expected one trusted device, found {trustedDevices.Count}.");

        var device = trustedDevices[0];

        var trust = await service.CheckTrustAsync(
            device, ct);

        if (trust != UChat.Crypto.Identity.IdentityTrustStatus.Trusted)
            throw new InvalidOperationException(
                "Verify recipient encryption keys first.");

        await service.QueueMessageAsync(
            conversationId,
            profile.AccountId,
            device.DeviceId,
            content,
            ct,
            operation,
            targetMessageId);

        if (SelectedConversation?.ConversationId == conversationId &&
            MessageText.Trim() == content)
        {
            MessageText = "";
        }

        WakeEncryption();

        RestoreEncryptedHistory(conversationId);

        Status = operation switch
        {
            EncryptedChatOperation.Edit =>
                "Encrypted edit queued",

            EncryptedChatOperation.Delete =>
                "Encrypted deletion queued",

            _ => "Encrypted message queued"
        };
    }
}





