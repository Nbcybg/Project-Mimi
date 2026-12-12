using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Mimi.Core.Desktop;
using Windows.UI;

namespace Mimi.App.Services;

/// <summary>
/// Dark, light, and the themes read from files, which lie over one of the two (<see cref="ThemePalette"/> has the
/// colours).
/// Every Mimi brush is one shared <see cref="SolidColorBrush"/> (App.xaml), so a switch recolours them in
/// place: everything on screen, in XAML or built in code, follows at once. Fluent's own controls follow
/// the root element's <see cref="FrameworkElement.RequestedTheme"/>, and take their accent from
/// <see cref="ControlTheme"/>.
/// </summary>
internal static class Theme
{
    public static string Current { get; private set; } = "dark";

    public static ElementTheme Element => Current == "light" ? ElementTheme.Light : ElementTheme.Dark;

    /// <summary>The theme file in use, or null for the built-in <see cref="Current"/>.</summary>
    public static ThemePalette? Custom { get; private set; }

    /// <summary>After a switch (pages that draw with their own colours redraw).</summary>
    public static event Action? Changed;

    public static uint ArgbOf(string name) => Custom?.ColorOf(name) ?? ThemePalette.BuiltInColor(name, Current);

    public static Color ColorOf(string name)
    {
        var argb = ArgbOf(name);
        return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    public static Brush Brush(string name) => (Brush)Application.Current.Resources[$"Mimi{name}Brush"];

    /// <summary>Makes sure every brush exists (App.xaml has the long-standing ones; the rest are added here).</summary>
    public static void Install()
    {
        var resources = Application.Current.Resources;
        foreach (var name in ThemePalette.BuiltIn.Keys)
        {
            var key = $"Mimi{name}Brush";
            if (!resources.ContainsKey(key)) resources[key] = new SolidColorBrush(ColorOf(name));
        }
    }

    /// <summary>Shows a built-in theme, or <paramref name="custom"/> over its base.</summary>
    public static void Apply(string theme, FrameworkElement? root, AppWindow? window, ThemePalette? custom = null)
    {
        theme = (custom?.Base ?? theme) == "light" ? "light" : "dark";
        var changed = theme != Current || !ReferenceEquals(custom, Custom);
        Current = theme;
        Custom = custom;
        Install();
        var resources = Application.Current.Resources;
        foreach (var name in ThemePalette.BuiltIn.Keys)
        {
            if (resources[$"Mimi{name}Brush"] is SolidColorBrush brush) brush.Color = ColorOf(name);
        }
        // Before the window is first laid out: a control takes these brushes when its template is applied.
        ControlTheme.Apply(theme, custom);
        if (root is not null) root.RequestedTheme = Element;
        if (window is not null)
        {
            window.TitleBar.PreferredTheme = theme == "light" ? TitleBarTheme.Light : TitleBarTheme.Dark;
            PaintCaptionButtons(window.TitleBar);
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Windows' own caption buttons on a clear ground: the window's glow runs up under them.</summary>
    private static void PaintCaptionButtons(AppWindowTitleBar bar)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var ink = ColorOf("Ink");
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = ink;
        bar.ButtonInactiveForegroundColor = ColorOf("Faint");
        bar.ButtonHoverBackgroundColor = Color.FromArgb(0x1C, ink.R, ink.G, ink.B);
        bar.ButtonPressedBackgroundColor = Color.FromArgb(0x12, ink.R, ink.G, ink.B);
    }

    /// <summary>A colour from "#rrggbb" (backgrounds chosen in the web's colour pickers).</summary>
    public static Color? Parse(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#') return null;
        try
        {
            var value = Convert.ToUInt32(hex[1..], 16);
            return Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static Color Transparent => Colors.Transparent;
}
