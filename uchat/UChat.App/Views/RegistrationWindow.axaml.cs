using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using UChat.App.Services;

namespace UChat.App.Views;

public partial class RegistrationWindow : Window
{
    private readonly AuthApiClient _authApi = new();

    private bool _isBusy;
    private RegistrationResult? _registration;

    public RegistrationWindow()
    {
        InitializeComponent();

        Closing += (_, e) =>
        {
            if (_isBusy)
                e.Cancel = true;
        };
    }

    private void OnLoginClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy || _registration is not null)
            return;

        PasswordBox.Text = "";

        var loginWindow = new LoginWindow();

        if (Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = loginWindow;
        }

        loginWindow.Show();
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

    private async void OnSignUpClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        ErrorText.IsVisible = false;

        var username = UsernameBox.Text?.Trim() ?? "";
        var displayName = DisplayNameBox.Text?.Trim() ?? "";
        var password = PasswordBox.Text ?? "";

        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(displayName) ||
            string.IsNullOrWhiteSpace(password))
        {
            ShowError("Fill in all fields.");
            return;
        }

        _isBusy = true;

        SignUpButton.IsEnabled = false;
        UsernameBox.IsEnabled = false;
        DisplayNameBox.IsEnabled = false;
        PasswordBox.IsEnabled = false;

        SignUpButton.Content = "Creating account...";

        try
        {
            _registration ??=
                await _authApi.RegisterWithRecoveryAsync(
                    username,
                    displayName,
                    password);

            SignUpButton.Content = "Signing in...";

            await _authApi.LoginAsync(
                _registration.Username,
                password);

            PasswordBox.Text = "";

            var recoveryWindow =
                new RecoveryCodesWindow(
                    _registration.RecoveryCodes,
                    _registration.Username);

            await recoveryWindow.ShowDialog(this);

            Array.Clear(_registration.RecoveryCodes);
            _registration = null;

            var mainWindow = new MainWindow();

            if (Application.Current?.ApplicationLifetime
                is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = mainWindow;
            }

            mainWindow.Show();

            _isBusy = false;
            Close();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isBusy = false;

            SignUpButton.IsEnabled = true;
            UsernameBox.IsEnabled = _registration is null;
            DisplayNameBox.IsEnabled = _registration is null;
            PasswordBox.IsEnabled = true;

            SignUpButton.Content = _registration is null
                ? "Sign up"
                : "Continue";
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
