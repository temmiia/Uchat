using Avalonia;
using Avalonia.Headless;
using System;

namespace UChat.App.Tests;

public sealed class AvaloniaTestApp
{
    private static readonly Lazy<bool> Initialization = new(() =>
    {
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .SetupWithoutStarting();

        return true;
    });

    public static void Initialize()
    {
        _ = Initialization.Value;
    }
}
