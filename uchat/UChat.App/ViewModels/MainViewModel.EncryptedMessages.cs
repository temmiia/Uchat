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

        var chat = SelectedConversation;

        if (chat is null ||
            chat.ConversationId != conversationId)
            throw new InvalidOperationException(
                "Conversation changed.");

        if (chat.IsGroup)
        {
            await service.QueueGroupMessageAsync(
                conversationId,
                content,
                ct,
                operation,
                targetMessageId);

            if (SelectedConversation?.ConversationId ==
                    conversationId &&
                MessageText.Trim() == content)
            {
                MessageText = "";
            }

            WakeEncryption();
            RestoreEncryptedHistory(conversationId);

            Status = operation switch
            {
                EncryptedChatOperation.Edit =>
                    "Encrypted group edit queued",

                EncryptedChatOperation.Delete =>
                    "Encrypted group deletion queued",

                _ => "Encrypted group message queued"
            };

            return;
        }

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

        var trustedDeviceIds =
            new System.Collections.Generic.List<Guid>();

        foreach (var candidate in devices)
        {
            if (candidate.AccountId != profile.AccountId)
                throw new InvalidOperationException(
                    "Recipient account mismatch.");

            var trust = await service.CheckTrustAsync(
                candidate, ct);

            if (trust !=
                UChat.Crypto.Identity.IdentityTrustStatus.Trusted)
            {
                throw new InvalidOperationException(
                    $"Verify encryption keys for {candidate.DeviceName}.");
            }

            trustedDeviceIds.Add(candidate.DeviceId);
        }

        if (trustedDeviceIds.Count == 0)
            throw new InvalidOperationException(
                "Recipient has no encryption devices.");

        await service.QueueMessagesAsync(
            conversationId,
            profile.AccountId,
            trustedDeviceIds,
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







