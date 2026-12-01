using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;

namespace Mimi.App.Controls;

/// <summary>The web app's small building blocks (app.css .card, .btn, .seg, .hint, h3) for pages built in code.</summary>
internal static class Ui
{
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
        if (tip is not null) ToolTipService.SetToolTip(button, tip);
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
    public static Border Seg<T>(IReadOnlyList<(T Value, string Label)> options, T current, Action<T> pick, string? id = null, int columns = 0)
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

    /// <summary>A label above a control, with an optional hint under it.</summary>
    public static StackPanel Field(string label, UIElement control, string? hint = null)
    {
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink2"), TextWrapping = TextWrapping.Wrap });
        box.Children.Add(control);
        if (hint is { Length: > 0 }) box.Children.Add(Hint(hint));
        return box;
    }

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

    public static ScrollViewer Scroll(UIElement content, double maxHeight = double.PositiveInfinity) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MaxHeight = maxHeight,
    };
}
