namespace Mimi.Core.Desktop;

/// <summary>
/// The accent colours of Windows' own controls (primary buttons, switches, sliders, checks, links), as AARRGGBB.
/// The built-in themes keep what Fluent makes of the accent ramp in App.xaml. A theme file that names
/// <c>Accent</c> or <c>AccentInk</c> colours the controls with them; one that names <c>AccentText</c> (or only
/// <c>Accent</c>) colours the links.
/// </summary>
public sealed record ControlColors(uint Fill, uint FillHover, uint FillPressed, uint Ink, uint InkPressed, uint Link, uint LinkHover, uint LinkPressed)
{
    public static ControlColors For(string baseTheme, ThemePalette? custom)
    {
        var light = baseTheme == "light";
        uint fill = light ? 0xFF2459E8 : 0xFF2563EB;
        const uint White = 0xFFFFFFFF;
        var ink = White;
        var inkPressed = 0xB3FFFFFFu;
        uint link = light ? 0xFF1D4ED8 : 0xFF9DBBFF;
        var linkHover = light ? 0xFF173EA8u : 0xFFC6D7FFu;
        var linkPressed = light ? 0xFF2459E8u : 0xFF9DBBFFu;

        if (custom is not null)
        {
            if (custom.Colors.ContainsKey("Accent") || custom.Colors.ContainsKey("AccentInk"))
            {
                fill = custom.ColorOf("Accent");
                ink = custom.ColorOf("AccentInk");
                inkPressed = Faded(ink, 0.7);
            }
            if (custom.Colors.TryGetValue("AccentText", out var own) || custom.Colors.TryGetValue("Accent", out own))
            {
                link = own;
                linkHover = Faded(own, 0.9);
                linkPressed = Faded(own, 0.8);
            }
        }
        // As Fluent does it: the same fill, a little more see-through under the pointer and when pressed.
        return new ControlColors(fill, Faded(fill, 0.9), Faded(fill, 0.8), ink, inkPressed, link, linkHover, linkPressed);
    }

    private static uint Faded(uint argb, double share) => ((uint)Math.Round((argb >> 24) * share) << 24) | (argb & 0x00FFFFFF);
}
