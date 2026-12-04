using System;
using System.Threading.Tasks;
using System.Linq;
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

        if (chat is null || chat.IsGroup ||
            service is null || local is null ||
            string.IsNullOrWhiteSpace(chat.TargetUsername))
        {
            Status = "Select a direct chat with encryption available";
            return;
        }

        try
        {
            var ct = _encryptionLifetime.Token;

            var profile = await _usersApi.GetUserProfileAsync(
                chat.TargetUsername, ct);

            if (profile is null)
                throw new InvalidOperationException(
                    "User profile unavailable.");

            var devices = await service.GetDevicesAsync(
                profile.AccountId, ct);

            if (devices.Length == 0)
            {
                Status = "Recipient has no encryption devices";
                return;
            }

            if (Application.Current?.ApplicationLifetime
                is not IClassicDesktopStyleApplicationLifetime desktop ||
                desktop.Windows.OfType<UChat.App.Views.MainWindow>().FirstOrDefault(w => w.IsVisible) is null)
            {
                return;
            }

            foreach (var device in devices)
            {
                var state = await service.CheckTrustAsync(
                    device, ct);

                if (state == IdentityTrustStatus.Changed)
                {
                    Status = "WARNING: Encryption identity changed";
                    return;
                }

                if (state == IdentityTrustStatus.Trusted)
                    continue;

                var window = new EncryptionVerificationWindow(
                    local, device);

                var accepted = await window.ShowDialog<bool>(
                    desktop.Windows.OfType<UChat.App.Views.MainWindow>().FirstOrDefault(w => w.IsVisible));

                if (!accepted)
                    return;

                ct.ThrowIfCancellationRequested();

                await service.TrustDeviceAsync(device, ct);
            }

            Status = "Encryption devices verified";
        }
        catch (Exception ex)
        {
            Status = $"Verification failed: {ex.Message}";
            System.Diagnostics.Debug.WriteLine(ex.ToString());
            Console.WriteLine(ex.ToString());
        }
    }
}


