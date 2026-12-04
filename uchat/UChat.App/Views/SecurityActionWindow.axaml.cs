using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using UChat.App.Services;
using Avalonia.Input;

namespace UChat.App.Views;

public enum SecurityAction
{
    EnableTwoFactor,
    DisableTwoFactor,
    RegenerateRecoveryCodes,
    ChangePassword
}

public partial class SecurityActionWindow : Window
{
    private readonly SecurityApiClient _security = new();

    private SecurityAction _action;
    private bool _setupCompleted;
    private bool _isBusy;
    private Bitmap? _qrBitmap;

    public SecurityActionWindow()
    {
        InitializeComponent();

        Closed += (_, _) =>
        {
            PasswordBox.Text = "";
            NewPasswordBox.Text = "";
            ConfirmPasswordBox.Text = "";
            CodeBox.Text = "";
            SecretText.Text = "";

            QrImage.Source = null;
            _qrBitmap?.Dispose();
        };

        Closing += (_, e) =>
        {
            if (_isBusy)
                e.Cancel = true;
        };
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
    private void OnCloseClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (!_isBusy)
            Close(new SecurityActionResult(false, null));
    }

    public SecurityActionWindow(
        SecurityAction action,
        bool twoFactorEnabled = false) : this()
    {
        _action = action;

        switch (action)
        {
            case SecurityAction.EnableTwoFactor:

                HeadingText.Text = "Enable 2FA";

                DescriptionText.Text =
                    "Confirm your password to set up an authenticator.";

                break;

            case SecurityAction.DisableTwoFactor:

                HeadingText.Text = "Disable 2FA";

                DescriptionText.Text =
                    "Your account will no longer require a second factor.";

                CodeBox.IsVisible = true;

                ConfirmButton.Content = "Disable 2FA";

                break;

            case SecurityAction.RegenerateRecoveryCodes:

                HeadingText.Text = "New recovery codes";

                DescriptionText.Text =
                    "All previous recovery codes will become invalid.";

                CodeBox.IsVisible = true;

                ConfirmButton.Content = "Generate 24 codes";

                break;

            case SecurityAction.ChangePassword:

                HeadingText.Text = "Change password";

                DescriptionText.Text =
                    "Use at least 12 characters. Other sessions will be terminated.";

                NewPasswordPanel.IsVisible = true;
                CodeBox.IsVisible = twoFactorEnabled;

                ConfirmButton.Content = "Change password";

                break;
        }
    }

    private async void OnConfirmClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        ErrorText.IsVisible = false;

        var password = PasswordBox.Text ?? "";
        var code = CodeBox.Text?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(password))
        {
            ShowError("Enter your current password.");
            return;
        }

        if (CodeBox.IsVisible &&
            string.IsNullOrWhiteSpace(code))
        {
            ShowError("Enter your authentication code.");
            return;
        }

        _isBusy = true;

        ConfirmButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        PasswordBox.IsEnabled = false;
        CodeBox.IsEnabled = false;
        NewPasswordBox.IsEnabled = false;
        ConfirmPasswordBox.IsEnabled = false;

        try
        {
            switch (_action)
            {
                case SecurityAction.EnableTwoFactor:

                    if (!_setupCompleted)
                    {
                        var setup =
                            await _security.SetupTwoFactorAsync(
                                password);

                        _qrBitmap =
                            TwoFactorQrService.Create(
                                setup.OtpauthUri);

                        QrImage.Source = _qrBitmap;
                        SecretText.Text = setup.Secret;

                        QrPanel.IsVisible = true;
                        CodeBox.IsVisible = true;

                        CodeBox.PlaceholderText =
                            "6-digit authentication code";

                        DescriptionText.Text =
                            "Scan this QR code using your authenticator app.";

                        ConfirmButton.Content = "Verify & enable";

                        _setupCompleted = true;

                        return;
                    }

                    var enabled =
                        await _security.ConfirmTwoFactorAsync(
                            password, code);

                    Finish(enabled.RecoveryCodes);

                    break;

                case SecurityAction.DisableTwoFactor:

                    await _security.DisableTwoFactorAsync(
                        password, code);

                    Finish(null);

                    break;

                case SecurityAction.RegenerateRecoveryCodes:

                    var regenerated =
                        await _security.RegenerateCodesAsync(
                            password, code);

                    Finish(regenerated.RecoveryCodes);

                    break;

                case SecurityAction.ChangePassword:

                    var newPassword =
                        NewPasswordBox.Text ?? "";

                    if (newPassword.Length < 12 ||
                        newPassword.Length > 256)
                    {
                        ShowError(
                            "Password must contain 12–256 characters.");

                        return;
                    }

                    if (newPassword != ConfirmPasswordBox.Text)
                    {
                        ShowError("Passwords do not match.");
                        return;
                    }

                    await _security.ChangePasswordAsync(
                        password,
                        newPassword,
                        CodeBox.IsVisible ? code : null);

                    Finish(null);

                    break;
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isBusy = false;

            ConfirmButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            PasswordBox.IsEnabled = true;
            CodeBox.IsEnabled = true;
            NewPasswordBox.IsEnabled = true;
            ConfirmPasswordBox.IsEnabled = true;
        }
    }

    private void Finish(string[]? codes)
    {
        _isBusy = false;

        Close(new SecurityActionResult(true, codes));
    }

    private void OnCancelClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (!_isBusy)
            Close(new SecurityActionResult(false, null));
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}

public sealed record SecurityActionResult(
    bool Success,
    string[]? RecoveryCodes);
