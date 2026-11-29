using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Mimi.App.Services;

/// <summary>
/// Dark and light, as the web app's two palettes (app.css <c>:root</c> and <c>[data-theme="light"]</c>), with the
/// quiet text colours (and the light accent under white words) darkened or lightened until they reach 4.5:1.
/// Every Mimi brush is one shared <see cref="SolidColorBrush"/> (App.xaml), so a switch recolours them in
/// place: everything on screen, in XAML or built in code, follows at once. Fluent's own controls follow
/// the root element's <see cref="FrameworkElement.RequestedTheme"/>.
/// </summary>
internal static class Theme
{
    // name: (dark, light) — the CSS variables of app.css.
    private static readonly Dictionary<string, (uint Dark, uint Light)> Palette = new()
    {
        ["Bg"] = (0xFF171215, 0xFFF8EBF0),
        ["Panel"] = (0xFF20191E, 0xFFFFFAFC),
        ["Raised"] = (0xFF2A2027, 0xFFFFF2F7),
        ["Hover"] = (0xFF33262F, 0xFFFBE3EC),
        ["Line"] = (0xFF40303A, 0xFFEAD0DB),
        ["LineSoft"] = (0xFF2E242C, 0xFFF3E0E8),
        ["LineStrong"] = (0xFF4B3844, 0xFFDDB9C8),
        ["Ink"] = (0xFFF2E7EC, 0xFF3D2533),
        ["Ink2"] = (0xFFD2BEC8, 0xFF654655),
        ["Muted"] = (0xFFAC95A0, 0xFF735662),
        ["Faint"] = (0xFF9A8390, 0xFF886171),
        ["Accent"] = (0xFFE08AA7, 0xFFC04D72),
        ["AccentInk"] = (0xFF2A121B, 0xFFFFFFFF),
        ["AccentText"] = (0xFFF2AEC3, 0xFFA94C6D),
        ["AccentSoft"] = (0x24E08AA7, 0x21CB6B8A),
        ["Ok"] = (0xFF7FCF9F, 0xFF357952),
        ["Warn"] = (0xFFE1B96C, 0xFF8D651A),
        ["Bad"] = (0xFFF08995, 0xFFC03E49),
        ["Info"] = (0xFF8DB8E8, 0xFF386FA3),
        // The web's .pill backgrounds: the same colours at 14% alpha (rgba(...,.14) over either theme's bg).
        ["OkTint"] = (0x247FCF9F, 0x243E8D5F),
        ["WarnTint"] = (0x24E1B96C, 0x24A9791F),
        ["BadTint"] = (0x24F08995, 0x24C64E58),
        ["InfoTint"] = (0x248DB8E8, 0x243970A5),
        ["Violet"] = (0xFFC3A6F2, 0xFF8460B8),
        ["User"] = (0xFF3B2733, 0xFFF6DFE8),
        ["UserLine"] = (0xFF563746, 0xFFEBC7D4),
        ["Code"] = (0xFF120E11, 0xFFFBEEF3),
        ["Act"] = (0xFFD6B98C, 0xFF8C5B3F),
        // Chat text over a character or a background (figure-tx / glass).
        ["Glass"] = (0xD6141115, 0xEBFFFAFC),
        ["GlassUser"] = (0xF03B2733, 0xF2F6DFE8),
        // The character-chat screen (app.css .solo / html[data-mode="mobile"] .solo).
        ["GlassButton"] = (0x29FFFFFF, 0x8CFFFFFF),
        ["GlassButtonLine"] = (0x4DFFFFFF, 0x3878465A),
        ["GlassInk"] = (0xFFFFFFFF, 0xFF3D2533),
        ["GlassPanel"] = (0x7314161C, 0xB8FFFAFC),
        ["SoloInput"] = (0x9E1C141A, 0xC7FFFAFC),
        ["SoloTx"] = (0xB314161C, 0xE6FFFAFC),
        ["SoloTxLine"] = (0x1AFFFFFF, 0x3DCB6B8A),
        ["SoloUser"] = (0xFFECE8E1, 0xFFC04D72),
        ["SoloUserInk"] = (0xFF1F1C18, 0xFFFFFFFF),
        ["SoloTime"] = (0x94FFFFFF, 0x8C3D2533),
        ["SoloUserTime"] = (0x8C1F1C18, 0x8CFFFFFF),
        ["SoloFade"] = (0xFF0E0F13, 0xFFF8EBF0),
    };

    public static string Current { get; private set; } = "dark";

    public static ElementTheme Element => Current == "light" ? ElementTheme.Light : ElementTheme.Dark;

    /// <summary>After a switch (pages that draw with their own colours redraw).</summary>
    public static event Action? Changed;

    public static Color ColorOf(string name, string? theme = null)
    {
        var (dark, light) = Palette[name];
        var argb = (theme ?? Current) == "light" ? light : dark;
        return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    public static Brush Brush(string name) => (Brush)Application.Current.Resources[$"Mimi{name}Brush"];

    /// <summary>Makes sure every brush exists (App.xaml has the long-standing ones; the rest are added here).</summary>
    public static void Install()
    {
        var resources = Application.Current.Resources;
        foreach (var name in Palette.Keys)
        {
            var key = $"Mimi{name}Brush";
            if (!resources.ContainsKey(key)) resources[key] = new SolidColorBrush(ColorOf(name));
        }
    }

    public static void Apply(string theme, FrameworkElement? root, AppWindow? window)
    {
        theme = theme == "light" ? "light" : "dark";
        var changed = theme != Current;
        Current = theme;
        Install();
        var resources = Application.Current.Resources;
        foreach (var name in Palette.Keys)
        {
            if (resources[$"Mimi{name}Brush"] is SolidColorBrush brush) brush.Color = ColorOf(name);
        }
        if (root is not null) root.RequestedTheme = Element;
        if (window is not null)
        {
            window.TitleBar.PreferredTheme = theme == "light" ? TitleBarTheme.Light : TitleBarTheme.Dark;
        }
        if (changed) Changed?.Invoke();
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
