using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using UChat.App.Services;

namespace UChat.App.Views;

public partial class RecoveryCodesWindow : Window
{
    private string[] _codes = [];
    private string _username = "";
    private bool _isExporting;
    private bool _allowClose;
    private bool _closeRequested;

    public RecoveryCodesWindow()
    {
        InitializeComponent();

        Opened += (_, _) =>
        {
            if (_codes.Length == 24)
            {
                OnExportClick(
                    ExportButton,
                    new RoutedEventArgs());
            }
        };

        Closing += (_, e) =>
        {
            if (_isExporting)
            {
                e.Cancel = true;
                return;
            }

            if (_allowClose ||
                SavedCheckBox.IsChecked == true)
            {
                return;
            }

            e.Cancel = true;

            StatusText.Text =
                "Your codes are not saved. Click close again to discard them.";

            if (_closeRequested)
            {
                _allowClose = true;
                e.Cancel = false;
            }

            _closeRequested = true;
        };

        Closed += (_, _) =>
        {
            CodesPanel.Children.Clear();

            Array.Clear(_codes);
            _codes = [];
        };
    }

    public RecoveryCodesWindow(
        string[] codes,
        string username) : this()
    {
        _codes = codes.ToArray();
        _username = username;

        RenderCodes();
    }

    private void RenderCodes()
    {
        CodesPanel.Children.Clear();

        for (var i = 0; i < _codes.Length; i++)
        {
            var number = new TextBlock
            {
                Text = $"RECOVERY CODE {i + 1:D2}",
                FontSize = 10,
                FontWeight = FontWeight.SemiBold
            };

            number.Bind(
                TextBlock.ForegroundProperty,
                this.GetResourceObservable("NeonBrush"));

            var code = _codes[i];

            var formatted = code.Length == 39
                ? code[..19] + Environment.NewLine + code[20..]
                : code;

            var codeText = new SelectableTextBlock
            {
                Text = formatted,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.Wrap
            };

            codeText.Bind(
                SelectableTextBlock.ForegroundProperty,
                this.GetResourceObservable("TextBrush"));

            var content = new StackPanel
            {
                Spacing = 6
            };

            content.Children.Add(number);
            content.Children.Add(codeText);

            var card = new Border
            {
                Width = 260,
                Child = content
            };

            card.Classes.Add("RecoveryCodeCard");

            CodesPanel.Children.Add(card);
        }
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
        Close();
    }

    private async void OnExportClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isExporting)
            return;

        _isExporting = true;
        _closeRequested = false;

        ExportButton.IsEnabled = false;
        ExportButton.Content = "Preparing PDF...";

        try
        {
            // Generate before opening the destination file.
            // A generation failure must not overwrite an existing PDF.
            using var pdf = new MemoryStream();

            RecoveryKitService.Save(
                pdf,
                _username,
                AuthSession.AccountId ?? "",
                _codes);

            pdf.Position = 0;

            var file =
                await StorageProvider.SaveFilePickerAsync(
                    new FilePickerSaveOptions
                    {
                        Title = "Save UChat Recovery Kit",
                        SuggestedFileName =
                            "UChat-Recovery-Kit.pdf",
                        DefaultExtension = "pdf",
                        FileTypeChoices =
                        [
                            new FilePickerFileType(
                                "PDF document")
                            {
                                Patterns = ["*.pdf"]
                            }
                        ]
                    });

            if (file is null)
                return;

            await using (var stream =
                await file.OpenWriteAsync())
            {
                if (stream.CanSeek)
                    stream.SetLength(0);

                await pdf.CopyToAsync(stream);
                await stream.FlushAsync();
            }

            SavedCheckBox.IsChecked = true;

            StatusText.Text =
                "Recovery Kit saved successfully. Keep it private.";
        }
        catch (Exception ex)
        {
            StatusText.Text =
                $"PDF export failed: {ex.Message}";
        }
        finally
        {
            _isExporting = false;
            ExportButton.IsEnabled = true;

            ExportButton.Content =
                "Save Recovery Kit as PDF";
        }
    }

    private void OnDoneClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (_isExporting)
            return;

        if (SavedCheckBox.IsChecked != true)
        {
            StatusText.Text =
                "Please save your recovery codes first.";

            return;
        }

        _allowClose = true;
        Close();
    }
}
