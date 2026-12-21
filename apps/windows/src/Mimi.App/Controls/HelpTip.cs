using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>
/// The app's own tooltip, replacing the plain string tooltip: a capped, wrapping card in the theme's
/// colours, with an optional bold title line. <c>tr:Tr.Tip</c>, <see cref="Ui.Button"/>,
/// <see cref="Ui.IconButton"/> and <see cref="Ui.Seg{T}"/> all write through here, so every hint already
/// on a screen gets the same look; new code calls <see cref="Set(FrameworkElement, string)"/> (or the
/// title+body overload) instead of <c>ToolTipService.SetToolTip(element, string)</c>.
/// The tooltip's <c>Tag</c> keeps the words it was made from, which <c>Tr</c> reads back to tell its own
/// text from words code put there later.
/// </summary>
internal static class HelpTip
{
    /// <summary>How wide a hint may grow before it wraps — about the window's own width, so it never leaves the screen.</summary>
    private const double MaxWidth = 340;

    /// <summary>
    /// Opens the guide (set by the app at launch): a "?" with no click of its own opens the topic for the
    /// page it sits on (<paramref name="topic"/> null = the current page's topic), so every "?" in every
    /// form lands somewhere useful without each form knowing the routing.
    /// </summary>
    public static Action<string?>? OpenGuide { get; set; }

    /// <summary>A custom tooltip from one body text; a blank line splits off a title ("Title\n\nBody").</summary>
    public static ToolTip Create(string body)
    {
        var cut = body.IndexOf("\n\n", StringComparison.Ordinal);
        return cut > 0 ? Create(body[..cut], body[(cut + 2)..]) : Create("", body);
    }

    /// <summary>A custom tooltip with a bold title over its body.</summary>
    public static ToolTip Create(string title, string body)
    {
        var stack = new StackPanel { Spacing = 3, MaxWidth = MaxWidth };
        if (title.Length > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush("Ink"),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        stack.Children.Add(new TextBlock
        {
            Text = body,
            FontSize = 13,
            Foreground = Theme.Brush("Ink2"),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        var tip = new ToolTip
        {
            Content = stack,
            Tag = title.Length > 0 ? $"{title}\n\n{body}" : body,
            FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        tip.Opened += (_, _) => Motion.TipIn(tip, SideOf(tip.Placement));
        tip.Closed += (_, _) => Motion.TipOut(tip);
        return tip;
    }

    /// <summary>The side of the tooltip that faces the element it belongs to: the side it grows from.</summary>
    private static Motion.PopupSide SideOf(PlacementMode placement) => placement switch
    {
        PlacementMode.Bottom => Motion.PopupSide.Top,
        PlacementMode.Left => Motion.PopupSide.Right,
        PlacementMode.Right => Motion.PopupSide.Left,
        _ => Motion.PopupSide.Bottom,
    };

    /// <summary>Puts the custom tooltip on an element (nothing when the body is empty).</summary>
    public static void Set(FrameworkElement element, string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return;
        ToolTipService.SetToolTip(element, Create(body));
    }

    /// <summary>Puts a titled custom tooltip on an element.</summary>
    public static void Set(FrameworkElement element, string? title, string? body)
    {
        if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(title)) return;
        ToolTipService.SetToolTip(element, Create(title ?? "", body ?? ""));
    }

    /// <summary>The words a tooltip was made from (its Tag), or the plain string tooltip, or null.</summary>
    public static string? WordsOf(FrameworkElement element) => ToolTipService.GetToolTip(element) switch
    {
        ToolTip tip when tip.Tag is string words => words,
        string words => words,
        _ => null,
    };

    /// <summary>The default name of a "?" button, asked for each time (never frozen in a static).</summary>
    private static string ButtonName() => Loc.T("help.button_name");

    /// <summary>The small round "?" button beside a label: hover/focus shows <paramref name="body"/>; click runs <paramref name="click"/>, or opens the guide (<see cref="OpenGuide"/>) at <paramref name="topic"/>.</summary>
    public static Button Icon(string body, Action? click = null, string? title = null, string? id = null, string? topic = null)
    {
        var caption = title is { Length: > 0 } heading ? heading : ButtonName();
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = "?",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Brush("AccentText"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Style = (Style)Application.Current.Resources["MimiGhostButton"],
            Width = 20,
            Height = 20,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, 1, 0, 0),
        };
        AutomationProperties.SetName(button, caption);
        if (id is not null) AutomationProperties.SetAutomationId(button, id);
        Set(button, caption, body);
        var act = click ?? (OpenGuide is null ? null : () => OpenGuide(topic));
        if (act is not null) button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A label with its "?" beside it: the label text at the usual field size, then the help button.</summary>
    public static StackPanel Label(string label, string body, Action? click = null, string? title = null, string? topic = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Brush("Ink2"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        });
        if (body.Length > 0 || click is not null || OpenGuide is not null) row.Children.Add(Icon(body, click, title, topic: topic));
        return row;
    }
}
