using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>The web app's small building blocks (app.css .card, .btn, .seg, .hint, h3) for pages built in code.</summary>
internal static class Ui
{
    /// <summary>Segoe Fluent glyphs used for icon-only buttons, so no page invents its own (emoji, "✕", …).</summary>
    public const string GlyphAdd = "\uE710";
    public const string GlyphCancel = "\uE711";
    public const string GlyphInfo = "\uE946";
    public const string GlyphPeople = "\uE77B";
    public const string GlyphBack = "\uE72B";
    public const string GlyphPrevious = "\uE76B";
    public const string GlyphNext = "\uE76C";
    public const string GlyphDown = "\uE70D";
    public const string GlyphRefresh = "\uE72C";
    public const string GlyphCheck = "\uE73E";
    public const string GlyphPlay = "\uE768";
    public const string GlyphDockLeft = "\uE90C";
    public const string GlyphDockRight = "\uE90D";
    public const string GlyphAudio = "\uE8D6";
    public const string GlyphVideo = "\uE714";
    public const string GlyphPicture = "\uE8B9";
    public const string GlyphDocument = "\uE8A5";
    public const string GlyphMore = "\uE712";

    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Title(string text, double size = 15) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Brush("Ink"),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>The small upper-case heading of a card (.card h2 / LANGUAGE).</summary>
    public static TextBlock Section(string text) => new() { Text = text, Style = Style("MimiSectionTitle") };

    public static TextBlock Hint(string text, string brush = "Muted") => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Theme.Brush(brush),
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Mono(string text, double size = 12) => new()
    {
        Text = text,
        FlowDirection = FlowDirection.LeftToRight,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = size,
        Foreground = Theme.Brush("Ink2"),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    public static Border Card(params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = 10 };
        foreach (var child in children) stack.Children.Add(child);
        return new Border { Style = Style("MimiCard"), Child = stack };
    }

    public static Button Button(string text, Action click, string kind = "", string? id = null, string? tip = null)
    {
        var button = new Button
        {
            Content = text,
            Style = Style(kind switch { "pri" => "MimiPrimaryButton", "ghost" => "MimiGhostButton", _ => "MimiButton" }),
        };
        if (id is not null) AutomationProperties.SetAutomationId(button, id);
        if (tip is not null) HelpTip.Set(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>
    /// A round icon-only button with its name and hover hint always set together: an icon without words must
    /// still say what it is (to the pointer and to automation), so both are required parts of the call.
    /// </summary>
    public static Button IconButton(string glyph, Action click, string name, string? tip = null, string? id = null, double size = 38, string foreground = "Ink2")
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = Math.Min(15, size * 0.42), Foreground = Theme.Brush(foreground) },
            Style = Style("MimiHeaderButton"),
            Width = size,
            Height = size,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Theme.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, name);
        if (id is not null) AutomationProperties.SetAutomationId(button, id);
        HelpTip.Set(button, tip ?? name);
        button.Click += (_, _) => click();
        return button;
    }

    public static StackPanel Row(double spacing = 6, params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    /// <summary>A wrapping row (buttons, chips).</summary>
    public static VariableSizedWrapGrid Wrap(params UIElement[] children)
    {
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemHeight = double.NaN };
        foreach (var child in children)
        {
            if (child is FrameworkElement element) element.Margin = new Thickness(0, 0, 6, 6);
            grid.Children.Add(child);
        }
        return grid;
    }

    /// <summary>
    /// The web's segmented control (.seg): one of several, the chosen one lit. <paramref name="pick"/> gets the value.
    /// <paramref name="columns"/> over 0 lays the choices out in rows of that many columns (labels stay readable).
    /// </summary>
    public static Border Seg<T>(IReadOnlyList<(T Value, string Label)> options, T current, Action<T> pick, string? id = null, int columns = 0, Func<T, string>? tipFor = null)
    {
        var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
        var perRow = columns > 0 ? columns : options.Count;
        for (var c = 0; c < perRow; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Without a row of its own for each line, every line is drawn on top of the first.
        for (var r = 0; r * perRow < options.Count; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var buttons = new List<ToggleButton>();
        // The chosen segment stays chosen: clicking it again must not unchoose it (a one-of-several control always has one).
        ToggleButton? selected = null;
        for (var i = 0; i < options.Count; i++)
        {
            var (value, label) = options[i];
            var button = new ToggleButton
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 7, 6, 7),
                FontSize = 13,
                IsChecked = Equals(value, current),
            };
            if (button.IsChecked == true) selected = button;
            if (tipFor?.Invoke(value) is { } tip) HelpTip.Set(button, tip);
            if (id is not null) AutomationProperties.SetAutomationId(button, $"{id}-{value}");
            // Checked, not Click: UI Automation toggles the button, and a programmatic toggle must pick too.
            button.Checked += (_, _) =>
            {
                selected = button;
                foreach (var other in buttons) if (!ReferenceEquals(other, button)) other.IsChecked = false;
                pick(value);
            };
            button.Unchecked += (_, _) =>
            {
                if (ReferenceEquals(selected, button)) button.IsChecked = true;
            };
            buttons.Add(button);
            Grid.SetRow(button, i / perRow);
            Grid.SetColumn(button, i % perRow);
            grid.Children.Add(button);
        }
        return new Border
        {
            Child = grid,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(22),
            Background = Theme.Brush("Raised"),
        };
    }

    /// <summary>A label above a control, with an optional hint under it. With <paramref name="helpTip"/> the label gets the small "?" button (Controls/HelpTip.cs): hover shows the custom tooltip, click runs <paramref name="helpClick"/> or opens the guide at <paramref name="helpTopic"/> (null = this page's topic).</summary>
    public static StackPanel Field(string label, UIElement control, string? hint = null, string? helpTip = null, Action? helpClick = null, string? helpTopic = null)
    {
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(helpTip is { Length: > 0 } || helpClick is not null || helpTopic is not null
            ? HelpTip.Label(label, helpTip ?? "", helpClick, topic: helpTopic)
            : new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink2"), TextWrapping = TextWrapping.Wrap });
        box.Children.Add(control);
        if (hint is { Length: > 0 }) box.Children.Add(Hint(hint));
        return box;
    }

    /// <summary>A section heading with its "?" beside it, for cards whose fields have no label of their own.</summary>
    public static StackPanel SectionWithHelp(string text, string body, Action? click = null, string? topic = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(new TextBlock { Text = text, Style = Style("MimiSectionTitle") });
        if (body.Length > 0 || click is not null || topic is not null) row.Children.Add(HelpTip.Icon(body, click, topic: topic));
        return row;
    }

    /// <summary>The "?" help button on its own (beside a control that is not a label).</summary>
    public static Button HelpButton(string body, Action? click = null, string? title = null, string? topic = null) => HelpTip.Icon(body, click, title, topic: topic);

    /// <summary>
    /// The web's status pill (<c>.pill ok/todo/bad/warn</c>): a 14% tinted background, all-round corners, 11px text.
    /// <paramref name="brush"/> "Ok" is ok, "Todo"/"Warn" the web's amber todo, "Bad" bad, "Info" the web's blue warn
    /// (the web's class <c>warn</c> is blue); anything else (the default "Muted") is the plain pill — no background.
    /// </summary>
    public static Border Pill(string text, string brush = "Muted")
    {
        var (tint, ink) = brush switch
        {
            "Ok" => ("OkTint", "Ok"),
            "Todo" or "Warn" => ("WarnTint", "Warn"),
            "Bad" => ("BadTint", "Bad"),
            "Info" => ("InfoTint", "Info"),
            _ => ((string?)null, "Ink2"),
        };
        return new Border
        {
            Child = new TextBlock { Text = text, FontSize = 11, Foreground = Theme.Brush(ink), TextWrapping = TextWrapping.Wrap },
            Background = tint is null ? null : Theme.Brush(tint),
            // A fixed radius: still round on one line, and not an oval when the words take two.
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 2, 9, 2),
            // As wide as its words, also in a column that would stretch it.
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>
    /// A vertical scroll for stacked pages. Horizontal scrolling stays disabled: the content is arranged to
    /// the viewport width, so a narrow window wraps instead of letting a fixed-width page slide sideways
    /// and clip its right edge (the chat settings bug after a resize).
    /// </summary>
    public static ScrollViewer Scroll(UIElement content, double maxHeight = double.PositiveInfinity) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        MaxHeight = maxHeight,
    };
}
