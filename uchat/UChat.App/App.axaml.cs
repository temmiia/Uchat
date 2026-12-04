using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using UChat.App.Views;
using PdfSharp.Fonts;

namespace UChat.App;

public partial class App : Application
{
    public override void Initialize()
    {
        if (System.OperatingSystem.IsWindows())
        {
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        }

        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new RegistrationWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
