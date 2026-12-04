using Avalonia.Markup.Xaml.MarkupExtensions;
using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using UChat.Crypto.Protocol;

namespace UChat.App.Views;

public sealed class EncryptionVerificationWindow : Window
{
    public EncryptionVerificationWindow(
        EncryptionDeviceResponse local,
        EncryptionDeviceResponse remote)
    {
        Title = "UChat - Verify encryption";
        Width = 560;
        Height = 470;
        MinWidth = 440;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Bind(BackgroundProperty,
            new DynamicResourceExtension("CanvasBrush"));

        var panel = new StackPanel
        {
            Spacing = 14,
            Margin = new Avalonia.Thickness(24)
        };

        TextBlock Label(string text, int size = 14)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = size,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            };

            label.Bind(TextBlock.ForegroundProperty,
                new DynamicResourceExtension("TextBrush"));

            return label;
        }

        TextBox Key(string value)
        {
            var box = new TextBox
            {
                Text = value,
                IsReadOnly = true,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            };

            box.Classes.Add("Pill");

            return box;
        }

        panel.Children.Add(Label("Verify encryption keys", 24));

        panel.Children.Add(Label(
            local.AccountId == remote.AccountId
                ? "Compare these keys on both of your devices. " +
                  "Do not confirm if they differ."
                : "Compare these keys directly with the other person. " +
                  "Do not confirm if they differ."));

        panel.Children.Add(Label("Your device key"));
        panel.Children.Add(Key(local.IdentityPublicKey));

        panel.Children.Add(Label(
            $"Remote device: {remote.DeviceName}"));

        panel.Children.Add(Key(remote.IdentityPublicKey));

        var confirm = new CheckBox
        {
            Content = "I compared the keys and they match."
        };

        panel.Children.Add(confirm);

        var trust = new Button
        {
            Content = "Trust this device",
            IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        trust.Classes.Add("Primary");

        confirm.IsCheckedChanged += (_, _) =>
            trust.IsEnabled = confirm.IsChecked == true;

        trust.Click += (_, _) => Close(true);

        panel.Children.Add(trust);

        var cancel = new Button
        {
            Content = "Cancel",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        cancel.Classes.Add("SecuritySecondary");
        cancel.Click += (_, _) => Close(false);

        panel.Children.Add(cancel);

        Content = new ScrollViewer
        {
            Content = panel
        };
    }
}


