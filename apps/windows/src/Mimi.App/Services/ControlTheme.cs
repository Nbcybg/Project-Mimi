using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Mimi.Core.Desktop;
using Windows.UI;

namespace Mimi.App.Services;

/// <summary>
/// Gives Fluent's own controls the theme's accent and surfaces. Their templates look these names up (WinUI's "lightweight
/// styling"), and an entry of the application's own wins over Fluent's. Each name gets a brush this class keeps
/// and recolours in place, like Mimi's brushes, so controls already on screen follow a change of theme.
/// The disabled colours stay Fluent's.
/// </summary>
internal static class ControlTheme
{
    private static readonly (Func<ControlColors, uint> Color, string[] Keys)[] Roles =
    [
        (colors => colors.Fill,
        [
            "AccentButtonBackground", "ToggleSwitchFillOn", "ToggleSwitchStrokeOn",
            "SliderThumbBackground", "SliderTrackValueFill",
            "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
            "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundStrokeIndeterminate",
            "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke",
            "ListViewItemSelectionIndicatorBrush", "ListViewItemSelectionIndicatorPointerOverBrush", "ListViewItemSelectionIndicatorPressedBrush",
            "ComboBoxItemPillFillBrush", "ProgressBarForeground", "ProgressRingForegroundThemeBrush",
        ]),
        (colors => colors.FillHover,
        [
            "AccentButtonBackgroundPointerOver", "ToggleSwitchFillOnPointerOver", "ToggleSwitchStrokeOnPointerOver",
            "SliderThumbBackgroundPointerOver", "SliderTrackValueFillPointerOver",
            "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver",
            "CheckBoxCheckBackgroundFillIndeterminatePointerOver", "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver",
            "RadioButtonOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver",
        ]),
        (colors => colors.FillPressed,
        [
            "AccentButtonBackgroundPressed", "ToggleSwitchFillOnPressed", "ToggleSwitchStrokeOnPressed",
            "SliderThumbBackgroundPressed", "SliderTrackValueFillPressed",
            "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed",
            "CheckBoxCheckBackgroundFillIndeterminatePressed", "CheckBoxCheckBackgroundStrokeIndeterminatePressed",
            "RadioButtonOuterEllipseCheckedFillPressed", "RadioButtonOuterEllipseCheckedStrokePressed",
        ]),
        (colors => colors.Ink,
        [
            "AccentButtonForeground", "AccentButtonForegroundPointerOver",
                        "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
            "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver",
            "CheckBoxCheckGlyphForegroundIndeterminate", "CheckBoxCheckGlyphForegroundIndeterminatePointerOver",
            "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed",
        ]),
        (colors => colors.InkPressed,
        [
            "AccentButtonForegroundPressed",
            "CheckBoxCheckGlyphForegroundCheckedPressed", "CheckBoxCheckGlyphForegroundIndeterminatePressed",
        ]),
        (colors => colors.Link, ["HyperlinkButtonForeground"]),
        (colors => colors.LinkHover, ["HyperlinkButtonForegroundPointerOver"]),
        (colors => colors.LinkPressed, ["HyperlinkButtonForegroundPressed"]),
    ];

    /// <summary>
    /// Fluent's surfaces in the theme's own colours (by palette name): flat white or navy buttons and boxes with a
    /// hairline, and a chosen chip in "Strong".
    /// </summary>
    private static readonly (string Color, string[] Keys)[] Surfaces =
    [
        ("Panel", ["ButtonBackground", "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "ComboBoxBackground", "ComboBoxBackgroundFocused"]),
        ("Hover", ["ButtonBackgroundPointerOver", "ComboBoxBackgroundPointerOver", "ToggleButtonBackgroundPointerOver"]),
        ("Raised", ["ButtonBackgroundPressed", "ComboBoxBackgroundPressed", "ToggleButtonBackground", "ToggleButtonBackgroundPressed"]),
        ("Line", ["ButtonBorderBrush", "ButtonBorderBrushPressed", "TextControlBorderBrush", "ComboBoxBorderBrush", "ToggleButtonBorderBrush"]),
        ("LineStrong", ["ButtonBorderBrushPointerOver", "TextControlBorderBrushPointerOver", "ComboBoxBorderBrushPointerOver"]),
        ("Accent", ["TextControlBorderBrushFocused"]),
        // Dialogs, pop-ups and folding boxes: in the theme's colours too, not Fluent's neutral grey.
        ("Panel", ["ContentDialogTopOverlay", "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground", "ComboBoxDropDownBackground", "ExpanderHeaderBackground", "ExpanderContentBackground"]),
        ("Bg", ["ContentDialogBackground"]),
        ("Line", ["ContentDialogBorderBrush", "ContentDialogSeparatorBorderBrush", "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush", "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush", "ComboBoxDropDownBorderBrush"]),
        ("Ink", ["ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed"]),
        ("Strong", ["ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed"]),
        ("StrongInk", ["ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed"]),
    ];

    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];

    public static void Apply(string baseTheme, ThemePalette? custom)
    {
        var colors = ControlColors.For(baseTheme, custom);
        var resources = Application.Current.Resources;
        foreach (var (role, keys) in Roles)
        {
            var argb = role(colors);
            Set(resources, keys, Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        }
        // Theme.Apply has already chosen the theme these are read from.
        foreach (var (name, keys) in Surfaces) Set(resources, keys, Theme.ColorOf(name));
    }

    private static void Set(ResourceDictionary resources, string[] keys, Color color)
    {
        foreach (var key in keys)
        {
            if (Brushes.TryGetValue(key, out var brush)) brush.Color = color;
            else resources[key] = Brushes[key] = new SolidColorBrush(color);
        }
    }
}
