using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using UChat.App.ViewModels;

namespace UChat.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        Mascot.TargetTitle = TitleText;

        var viewModel = new MainViewModel();
        DataContext = viewModel;

        viewModel.ScrollToMessageRequested = message =>
        {
            var container = MessagesItemsControl.ContainerFromItem(message);
            container?.BringIntoView();
        };

        viewModel.PickAvatarFileFunc = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Avatar Image",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Images (*.png, *.jpg, *.jpeg, *.gif, *.webp)")
                    {
                        Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp" }
                    }
                }
            });

            if (files.Count == 0)
                return null;

            var file = files[0];
            var stream = await file.OpenReadAsync();
            return new StreamWithFileName(stream, file.Name);
        };

        Opened += async (_, _) =>
        {
            await viewModel.InitializeAsync();
        };

        // Messages count as read only while the window is in the foreground
        Activated += (_, _) => viewModel.SetWindowActive(true);
        Deactivated += (_, _) => viewModel.SetWindowActive(false);

        // "(3) UChat" in the title bar / taskbar when there are unread messages
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.WindowTitle))
                Title = viewModel.WindowTitle;
        };

        Closed += async (_, _) =>
        {
            await viewModel.DisposeAsync();
        };
    }

    private async void OnAccountSecurityClick(
    object? sender,
    RoutedEventArgs e)
    {
        var securityWindow = new AccountSecurityWindow();

        var loggedOut =
            await securityWindow.ShowDialog<bool>(this);

        if (loggedOut)
        {
            new LoginWindow().Show();
            Close();
        }
    }
    private void OnMessageContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control control &&
            control.DataContext is not Models.ChatMessage)
        {
            e.Handled = true;
        }
    }

    private void OnEditMessageClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            sender is MenuItem item &&
            item.CommandParameter is Models.ChatMessage message)
        {
            vm.StartEditCommand.Execute(message);
        }
    }

    private async void OnDeleteMessageClick(
        object? sender,
        RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            sender is MenuItem item &&
            item.CommandParameter is Models.ChatMessage message &&
            vm.DeleteMessageCommand.CanExecute(message))
        {
            await vm.DeleteMessageCommand.ExecuteAsync(message);
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnChatCardTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsProfileTabOpen)
        {
            vm.CloseProfileTabCommand.Execute(null);
        }
    }

    private void OnInputGotFocus(object? sender, RoutedEventArgs e)
    {
        SetInputFrameFocus(sender, true);
    }

    private void OnInputLostFocus(object? sender, RoutedEventArgs e)
    {
        SetInputFrameFocus(sender, false);
    }

    private static void SetInputFrameFocus(object? sender, bool isFocused)
    {
        if (sender is not Control input)
        {
            return;
        }

        for (var ancestor = input.GetVisualParent(); ancestor is not null; ancestor = ancestor.GetVisualParent())
        {
            if (ancestor is Border frame && frame.Classes.Contains("InputFrame"))
            {
                frame.Classes.Set("focused", isFocused);
                return;
            }
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

}
