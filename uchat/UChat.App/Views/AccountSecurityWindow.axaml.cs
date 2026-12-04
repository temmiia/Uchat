using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using UChat.App.Services;
using Avalonia.Input;

namespace UChat.App.Views;

public partial class AccountSecurityWindow : Window
{
    private readonly SecurityApiClient _security = new();

    private bool _isBusy;
    private bool _twoFactorEnabled;
    private bool _loggedOut;

    public AccountSecurityWindow()
    {
        InitializeComponent();

        Opened += async (_, _) =>
            await ExecuteAsync(LoadAsync);
    }

    private async Task LoadAsync()
    {
        var sessions = await _security.GetSessionsAsync();

        SessionsPanel.Children.Clear();

        foreach (var session in sessions)
        {
            var details = new StackPanel
            {
                Spacing = 5
            };

            var deviceName = new TextBlock
            {
                Text = session.DeviceName,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };

            details.Children.Add(deviceName);

            var status = new TextBlock
            {
                Text = session.IsCurrent
                    ? "Current session"
                    : $"Last active: {session.LastActivityAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}",
                FontSize = 12,
                Opacity = 0.75
            };

            details.Children.Add(status);

            if (!string.IsNullOrWhiteSpace(session.IpAddress))
            {
                details.Children.Add(new TextBlock
                {
                    Text = $"IP: {session.IpAddress}",
                    FontSize = 11,
                    Opacity = 0.65
                });
            }

            if (!session.IsCurrent)
            {
                var revokeButton = new Button
                {
                    Content = "Revoke session"
                };
                revokeButton.Classes.Add("SecuritySecondary");
                revokeButton.Classes.Add("SecurityDanger");

                revokeButton.Click += async (_, _) =>
                {
                    await ExecuteAsync(async () =>
                    {
                        await _security.RevokeSessionAsync(
                            session.SessionId);

                        await LoadAsync();
                    });
                };

                details.Children.Add(revokeButton);
            }

            var card = new Border
            {
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14),
                Child = details
            };

            card.Classes.Add("ProfileSection");

            SessionsPanel.Children.Add(card);
        }

        var factor = await _security.GetTwoFactorStatusAsync();
        _twoFactorEnabled = factor.Enabled;

        EnableTwoFactorButton.IsVisible = !factor.Enabled;
        DisableTwoFactorButton.IsVisible = factor.Enabled;
        RecoveryCodesButton.IsVisible = factor.Enabled;


        TwoFactorStatusText.Text = factor.Enabled
            ? "Enabled"
            : "Disabled";

        RecoveryStatusText.Text = factor.Enabled
            ? $"{factor.RemainingRecoveryCodes} recovery codes remaining"
            : "Protect your account with an authenticator app.";

        RevokeOthersButton.IsEnabled = sessions.Count > 1;
    }

    private void OnDragAreaPointerPressed(
    object? sender,
    PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this)
            .Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnMinimizeClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (!_isBusy)
            WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(
        object? sender,
        RoutedEventArgs e)
    {
        WindowState =
            WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
    }

    private async Task ExecuteAsync(Func<Task> action)
    {
        if (_isBusy)
            return;

        _isBusy = true;
        StatusText.IsVisible = false;

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            StatusText.IsVisible = true;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async void OnRevokeOthersClick(
        object? sender,
        RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            await _security.RevokeOthersAsync();
            await LoadAsync();
        });
    }

    private async void OnLogoutClick(
        object? sender,
        RoutedEventArgs e)
    {
        await ExecuteAsync(async () =>
        {
            await _security.LogoutAsync();

            _loggedOut = true;
            Close(true);
        });
    }

    private void OnCloseClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (!_isBusy)
            Close(_loggedOut);
    }
    private async Task RunSecurityActionAsync(
    SecurityAction action)
    {
        await ExecuteAsync(async () =>
        {
            var window = new SecurityActionWindow(
                action,
                _twoFactorEnabled);

            var result =
                await window.ShowDialog<SecurityActionResult?>(
                    this);

            if (result?.Success != true)
                return;

            if (result.RecoveryCodes is { Length: > 0 } codes)
            {
                try
                {
                    var recoveryWindow =
                        new RecoveryCodesWindow(
                            codes,
                            AuthSession.AccountId ?? "");

                    await recoveryWindow.ShowDialog(this);
                }
                finally
                {
                    Array.Clear(codes);
                }
            }

            await LoadAsync();
        });
    }

    private async void OnEnableTwoFactorClick(
        object? sender,
        RoutedEventArgs e)
    {
        await RunSecurityActionAsync(
            SecurityAction.EnableTwoFactor);
    }

    private async void OnDisableTwoFactorClick(
        object? sender,
        RoutedEventArgs e)
    {
        await RunSecurityActionAsync(
            SecurityAction.DisableTwoFactor);
    }

    private async void OnRecoveryCodesClick(
        object? sender,
        RoutedEventArgs e)
    {
        await RunSecurityActionAsync(
            SecurityAction.RegenerateRecoveryCodes);
    }

    private async void OnChangePasswordClick(
        object? sender,
        RoutedEventArgs e)
    {
        await RunSecurityActionAsync(
            SecurityAction.ChangePassword);
    }
}
