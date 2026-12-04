using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using UChat.App.Services;
using UChat.App.Views;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    private EncryptionDeviceResponse? _localEncryptionDevice;

    [RelayCommand]
    private async Task VerifyEncryptionAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var chat = SelectedConversation;
        var service = _encryptedChat;
        var local = _localEncryptionDevice;

        if (chat is null || service is null || local is null)
        {
            Status = "Encryption is not ready";
            return;
        }

        try
        {
            var ct = _encryptionLifetime.Token;
            var accountId = local.AccountId;

            var members = await new ConversationsApiClient()
                .GetEncryptionMembersAsync(
                    chat.ConversationId, ct);

            var accounts = new HashSet<string>(
                members.Select(x => x.AccountId));

            if (!accounts.Contains(accountId))
                throw new InvalidOperationException(
                    "Conversation membership changed.");

            if (Application.Current?.ApplicationLifetime
                is not IClassicDesktopStyleApplicationLifetime desktop)
                return;

            var owner = desktop.Windows
                .OfType<MainWindow>()
                .FirstOrDefault(w => w.IsVisible);

            if (owner is null)
                return;

            foreach (var member in members)
            {
                if (member.AccountId == accountId)
                    continue;

                var devices = await service.GetDevicesAsync(
                    member.AccountId, ct);

                if (devices.Length == 0)
                {
                    throw new InvalidOperationException(
                        $"{member.Username} has no encryption devices.");
                }

                foreach (var device in devices)
                {
                    ct.ThrowIfCancellationRequested();

                    if (device.AccountId != member.AccountId)
                        throw new InvalidOperationException(
                            "Device account mismatch.");

                    var state = await service.CheckTrustAsync(
                        device, ct);

                    if (state == IdentityTrustStatus.Changed)
                    {
                        Status =
                            $"WARNING: Identity changed: {member.Username}";

                        return;
                    }

                    if (state == IdentityTrustStatus.Trusted)
                        continue;

                    Status =
                        $"Verify {member.Username}: {device.DeviceName}";

                    var window =
                        new EncryptionVerificationWindow(
                            local, device);

                    var accepted =
                        await window.ShowDialog<bool>(owner);

                    if (!accepted)
                    {
                        Status = "Verification cancelled";
                        return;
                    }

                    ct.ThrowIfCancellationRequested();

                    if (_encryptedChat != service ||
                        _localEncryptionDevice?.DeviceId !=
                            local.DeviceId ||
                        SelectedConversation?.ConversationId !=
                            chat.ConversationId)
                    {
                        throw new InvalidOperationException(
                            "Encryption session changed.");
                    }

                    var currentMembers =
                        await new ConversationsApiClient()
                            .GetEncryptionMembersAsync(
                                chat.ConversationId, ct);

                    if (!currentMembers.Any(x =>
                        x.AccountId == member.AccountId))
                    {
                        throw new InvalidOperationException(
                            "Member is no longer available.");
                    }

                    var currentDevices =
                        await service.GetDevicesAsync(
                            member.AccountId, ct);

                    var current = currentDevices.SingleOrDefault(x =>
                        x.AccountId == member.AccountId &&
                        x.DeviceId == device.DeviceId &&
                        x.IdentityPublicKey ==
                            device.IdentityPublicKey);

                    if (current is null)
                        throw new InvalidOperationException(
                            "Device identity changed.");

                    await service.TrustDeviceAsync(current, ct);
                }
            }

            Status = chat.IsGroup
                ? "Group encryption devices verified"
                : "Encryption devices verified";

            WakeEncryption();
        }
        catch (Exception ex)
        {
            Status = $"Verification failed: {ex.Message}";
            Console.WriteLine(ex.ToString());
        }
    }
}
