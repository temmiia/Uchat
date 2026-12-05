using UChat.Crypto.Identity;
using UChat.App.Views;
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using CommunityToolkit.Mvvm.Input;
using UChat.App.Services;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    [RelayCommand]
    private async Task ManageEncryptionDevicesAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var service = _encryptedChat;
        var local = _localEncryptionDevice;

        if (service is null || local is null)
            return;

        var ct = _encryptionLifetime.Token;

        try
        {
            var accountId = AuthSession.AccountId
                ?? throw new InvalidOperationException(
                    "Not authenticated.");

            var devices = await service.GetDevicesAsync(
                accountId, ct);

            if (Application.Current?.ApplicationLifetime
                is not IClassicDesktopStyleApplicationLifetime desktop)
                return;

            var owner = desktop.Windows
                .OfType<UChat.App.Views.MainWindow>()
                .FirstOrDefault(w => w.IsVisible);

            if (owner is null)
                return;

            var window = new Window
            {
                Title = "UChat - Encryption devices",
                Width = 580,
                Height = 480,
                MinWidth = 440,
                MinHeight = 340,
                WindowStartupLocation =
                    WindowStartupLocation.CenterOwner
            };

            window.Bind(
                Window.BackgroundProperty,
                new DynamicResourceExtension("CanvasBrush"));

            var panel = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 14
            };

            panel.Children.Add(new TextBlock
            {
                Text = "Encryption devices",
                FontSize = 25
            });

            panel.Children.Add(new TextBlock
            {
                Text = "Verify your other devices to enable encrypted synchronization. Revoke devices you no longer use.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });

            foreach (var device in devices)
            {
                var current = device.DeviceId == local.DeviceId;

                var card = new StackPanel
                {
                    Spacing = 8
                };

                card.Children.Add(new TextBlock
                {
                    Text = device.DeviceName +
                        (current ? " - Current device" : ""),
                    FontSize = 16
                });

                card.Children.Add(new TextBox
                {
                    Text = device.DeviceId.ToString(),
                    IsReadOnly = true,
                    Classes = { "Pill" }
                });

                if (!current)
                {
                    var state = await service.CheckTrustAsync(
                        device, ct);

                    var trustLabel = new TextBlock
                    {
                        Text = state switch
                        {
                            IdentityTrustStatus.Trusted =>
                                "Verified device",
                            IdentityTrustStatus.Changed =>
                                "WARNING: Identity changed",
                            _ => "Not verified"
                        }
                    };

                    trustLabel.Bind(
                        TextBlock.ForegroundProperty,
                        new DynamicResourceExtension(
                            state == IdentityTrustStatus.Changed
                                ? "DangerBrush"
                                : "TextBrush"));

                    var verify = new Button
                    {
                        Content = "Verify device",
                        IsEnabled =
                            state == IdentityTrustStatus.Unknown,
                        HorizontalAlignment =
                            HorizontalAlignment.Stretch,
                        Classes = { "SecuritySecondary" }
                    };

                    verify.Click += async (_, _) =>
                    {
                        if (!OperatingSystem.IsWindows())
                            return;

                        verify.IsEnabled = false;

                        try
                        {
                            ct.ThrowIfCancellationRequested();

                            if (device.AccountId != accountId ||
                                AuthSession.AccountId != accountId ||
                                _encryptedChat != service ||
                                _localEncryptionDevice?.DeviceId !=
                                    local.DeviceId)
                            {
                                throw new InvalidOperationException(
                                    "Encryption session changed.");
                            }

                            var dialog =
                                new EncryptionVerificationWindow(
                                    local, device);

                            var accepted =
                                await dialog.ShowDialog<bool>(window);

                            if (!accepted)
                                return;

                            ct.ThrowIfCancellationRequested();

                            if (AuthSession.AccountId != accountId ||
                                _encryptedChat != service ||
                                _localEncryptionDevice?.DeviceId !=
                                    local.DeviceId)
                            {
                                throw new InvalidOperationException(
                                    "Encryption session changed.");
                            }

                            var active = await service.GetDevicesAsync(
                                accountId, ct);

                            var candidate = active.SingleOrDefault(
                                x => x.DeviceId == device.DeviceId &&
                                     x.AccountId == accountId);

                            if (candidate is null ||
                                candidate.IdentityPublicKey !=
                                    device.IdentityPublicKey)
                            {
                                throw new InvalidOperationException(
                                    "Device identity is no longer available.");
                            }

                            await service.TrustDeviceAsync(
                                candidate, ct);

                            state = IdentityTrustStatus.Trusted;
                            trustLabel.Text = "Verified device";
                            Status = "Own device verified";

                            WakeEncryption();
                        }
                        catch (Exception ex)
                        {
                            Status = $"Verification failed: {ex.Message}";
                        }
                        finally
                        {
                            verify.IsEnabled =
                                state == IdentityTrustStatus.Unknown;
                        }
                    };

                    card.Children.Add(trustLabel);
                    card.Children.Add(verify);

                    var confirm = new CheckBox
                    {
                        Content = "I no longer use this device"
                    };

                    var revoke = new Button
                    {
                        Content = "Revoke device",
                        IsEnabled = false,
                        HorizontalAlignment =
                            HorizontalAlignment.Stretch,
                        Classes = { "SecuritySecondary" }
                    };

                    confirm.IsCheckedChanged += (_, _) =>
                        revoke.IsEnabled =
                            confirm.IsChecked == true;

                    revoke.Click += async (_, _) =>
                    {
                        revoke.IsEnabled = false;

                        try
                        {
                            ct.ThrowIfCancellationRequested();

                            if (AuthSession.AccountId != accountId ||
                                _encryptedChat != service ||
                                _localEncryptionDevice?.DeviceId !=
                                    local.DeviceId ||
                                device.DeviceId == local.DeviceId)
                            {
                                throw new InvalidOperationException(
                                    "Encryption session changed.");
                            }

                            await new EncryptionApiClient()
                                .RevokeDeviceAsync(
                                    device.DeviceId, ct);

                            panel.Children.Remove(card);
                            Status = "Encryption device revoked";
                        }
                        catch (Exception ex)
                        {
                            Status = $"Revoke failed: {ex.Message}";
                            revoke.IsEnabled = true;
                        }
                    };

                    card.Children.Add(confirm);
                    card.Children.Add(revoke);
                }

                panel.Children.Add(card);
                panel.Children.Add(new Separator());
            }

            var close = new Button
            {
                Content = "Close",
                HorizontalAlignment =
                    HorizontalAlignment.Stretch,
                Classes = { "Primary" }
            };

            close.Click += (_, _) => window.Close();

            panel.Children.Add(close);

            window.Content = new ScrollViewer
            {
                Content = panel
            };

            await window.ShowDialog(owner);
        }
        catch (Exception ex)
        {
            Status = $"Device management failed: {ex.Message}";
        }
    }
}

