using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace UChat.App.Services;

public sealed record AppTheme(
    string Name, string Title, ThemeVariant Variant,
    string Canvas, string Sidebar, string SidebarCard, string Surface,
    string Card, string Field, string Border,
    string Accent, string Neon, string Text, string Muted, string Danger,
    string SelFrom, string SelTo);

public static class ThemeService
{
    public static IReadOnlyList<AppTheme> All { get; } =
    [
        new("Dark Magic", "🔮 Dark Magic", ThemeVariant.Dark,
            "#130E1F", "#0D0817", "#1D1530", "#1D1530", "#2A1F47", "#130E1F", "#3B2A63",
            "#7C3AED", "#A855F7", "#F3EEFF", "#A79BC7", "#FF6B6B", "#4A217A", "#2A1248"),

        new("Midnight Blue", "🌌 Midnight Blue", ThemeVariant.Dark,
            "#0B1220", "#070C16", "#141F36", "#141F36", "#1E2D4D", "#0B1220", "#2A3F6B",
            "#2563EB", "#60A5FA", "#EAF1FF", "#93A4C8", "#FF6B6B", "#1E3A8A", "#0F1F4D"),

        new("Cyber Neon", "⚡ Cyber Neon", ThemeVariant.Dark,
            "#0A0A0F", "#050508", "#14141F", "#14141F", "#1F1F2E", "#0A0A0F", "#2E2E4A",
            "#D946EF", "#22D3EE", "#F5F5FF", "#9A9AB8", "#FF5C7A", "#6B21A8", "#2E1065"),

        new("Sakura Dream", "🌸 Sakura Dream", ThemeVariant.Light,
            "#F2CEDC", "#E6B3C7", "#F5D6E3", "#F7DCE7", "#EBC1D2", "#F5DCE6", "#D48CA8",
            "#DB2777", "#EC4899", "#2E1020", "#6E4458", "#DC2626", "#EC4899", "#BE185D"),
    ];

    public static int IndexOf(string? name)
    {
        var i = All.ToList().FindIndex(t => t.Name == name);
        return i < 0 ? 0 : i;
    }

    public static void Apply(string? name)
    {
        if (Application.Current is not { } app) return;
        var t = All[IndexOf(name)];

        app.RequestedThemeVariant = t.Variant;

        Set(app, "CanvasBrush", t.Canvas);
        Set(app, "SidebarBrush", t.Sidebar);
        Set(app, "SidebarCardBrush", t.SidebarCard);
        Set(app, "SurfaceBrush", t.Surface);
        Set(app, "CardBrush", t.Card);
        Set(app, "FieldBrush", t.Field);
        Set(app, "BorderBrushMagic", t.Border);
        Set(app, "AccentBrush", t.Accent);
        Set(app, "NeonBrush", t.Neon);
        Set(app, "TextBrush", t.Text);
        Set(app, "MutedTextBrush", t.Muted);
        Set(app, "DangerBrush", t.Danger);

        app.Resources["AccentGradientBrush"] = Gradient(t.Accent, t.Neon);
        app.Resources["SelectedChatGradientBrush"] = Gradient(t.SelFrom, t.SelTo);
    }

    private static void Set(Application app, string key, string hex)
        => app.Resources[key] = new SolidColorBrush(Color.Parse(hex));

    private static LinearGradientBrush Gradient(string from, string to) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse(from), 0), new GradientStop(Color.Parse(to), 1) }
    };
}
