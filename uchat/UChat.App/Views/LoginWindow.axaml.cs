using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using UChat.App.Services;

namespace UChat.App.Views;

public partial class LoginWindow : Window
{
    private readonly AuthApiClient _authApi = new();

    private bool _requiresTwoFactor;
    private bool _isBusy;

    public LoginWindow()
    {
        InitializeComponent();
    }

    private void OnRegisterClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        PasswordBox.Text = string.Empty;
        TwoFactorBox.Text = string.Empty;

        var registrationWindow = new RegistrationWindow();

        registrationWindow.Show();
        Close();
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

    private void OnBackToLoginClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        _requiresTwoFactor = false;

        CredentialsPanel.IsVisible = true;
        TwoFactorPanel.IsVisible = false;
        RegisterButton.IsVisible = true;

        HeadingText.Text = "Welcome back!";
        LogoText.Text = "✱";
        LoginButton.Content = "Log in";

        PasswordBox.Text = string.Empty;
        TwoFactorBox.Text = string.Empty;
        ErrorText.IsVisible = false;

        PasswordBox.Focus();
    }

    private void ShowTwoFactor()
    {
        _requiresTwoFactor = true;

        CredentialsPanel.IsVisible = false;
        TwoFactorPanel.IsVisible = true;
        RegisterButton.IsVisible = false;

        HeadingText.Text = "Two-step verification";
        LogoText.Text = "✱";
        LoginButton.Content = "Verify & log in";

        ErrorText.IsVisible = false;
        TwoFactorBox.Text = string.Empty;
        TwoFactorBox.Focus();
    }

    private async void OnLoginClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        ErrorText.IsVisible = false;

        var username = UsernameBox.Text?.Trim() ?? "";
        var password = PasswordBox.Text ?? "";

        var code = _requiresTwoFactor
            ? TwoFactorBox.Text?.Trim()
            : null;

        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(password))
        {
            ShowError("Enter username and password.");
            return;
        }

        if (_requiresTwoFactor &&
            string.IsNullOrWhiteSpace(code))
        {
            ShowError("Enter your authentication code.");
            return;
        }

        _isBusy = true;

        LoginButton.IsEnabled = false;
        RegisterButton.IsEnabled = false;
        UsernameBox.IsEnabled = false;
        PasswordBox.IsEnabled = false;
        TwoFactorBox.IsEnabled = false;

        LoginButton.Content = "Please wait...";

        try
        {
            await _authApi.LoginAsync(
                username,
                password,
                code);

            PasswordBox.Text = string.Empty;
            TwoFactorBox.Text = string.Empty;

            new MainWindow().Show();
            Close();
        }
        catch (TwoFactorRequiredException)
        {
            ShowTwoFactor();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isBusy = false;

            LoginButton.IsEnabled = true;
            RegisterButton.IsEnabled = true;
            UsernameBox.IsEnabled = true;
            PasswordBox.IsEnabled = true;
            TwoFactorBox.IsEnabled = true;

            LoginButton.Content = _requiresTwoFactor
                ? "Verify & log in"
                : "Log in";

            if (_requiresTwoFactor)
                TwoFactorBox.Focus();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
