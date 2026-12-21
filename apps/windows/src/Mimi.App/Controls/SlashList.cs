using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;

namespace Mimi.App.Controls;

/// <summary>
/// The list that opens over a composer while "/" (commands and skills) or "@" (files) is typed. Up and Down move,
/// Enter or Tab take, Esc closes; a click takes too. The composer passes its keys to <see cref="Key"/>.
/// </summary>
internal sealed class SlashList : UserControl
{
    private readonly StackPanel rows = new() { Spacing = 1 };
    private readonly ScrollViewer scroll;
    private readonly Border frame;
    private readonly List<(Button Button, SlashItem Item)> shown = [];
    private int chosen;
    /// <summary>A newer show or hide cancels the one queued before it.</summary>
    private int generation;
    /// <summary>The list is fading away: a show takes it back, another hide lets it finish.</summary>
    private bool leaving;

    /// <summary>The line taken, by key or click.</summary>
    public event Action<SlashItem>? Picked;

    public SlashList()
    {
        scroll = Ui.Scroll(rows, maxHeight: 280);
        frame = new Border
        {
            Child = scroll,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("Panel"),
            BorderBrush = Theme.Brush("LineStrong"),
        };
        Content = frame;
        IsTabStop = false;
        FontFamily = (FontFamily)Application.Current.Resources["MimiFont"];
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "SlashList");
    }

    public bool Shown => Visibility == Visibility.Visible;

    public void Hide()
    {
        if (!Shown || !Motion.Micro)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (leaving) return;
        leaving = true;
        var token = ++generation;
        Motion.PopupOut(frame, () =>
        {
            if (token != generation) return;
            leaving = false;
            Visibility = Visibility.Collapsed;
        });
    }

    public void Show(IReadOnlyList<SlashItem> items)
    {
        var wasShown = Shown && !leaving;
        // A fade still on its way must not hide the list again once it is back.
        generation++;
        leaving = false;
        rows.Children.Clear();
        shown.Clear();
        chosen = 0;
        SlashKind? group = null;
        foreach (var item in items)
        {
            if (item.Kind != group)
            {
                group = item.Kind;
                var heading = item.Kind switch
                {
                    SlashKind.Command => Loc.T("slash.commands"),
                    SlashKind.Skill => Loc.T("slash.skills"),
                    _ => Loc.T("slash.files"),
                };
                rows.Children.Add(new TextBlock { Text = heading, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.Brush("Faint"), Margin = new Thickness(10, 6, 10, 2) });
            }
            var button = Row(item);
            shown.Add((button, item));
            rows.Children.Add(button);
        }
        if (shown.Count == 0)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        Paint();
        // Typing to filter rebuilds the rows: only a list that was not on screen arrives.
        if (!wasShown)
        {
            Motion.PopupIn(frame, Motion.PopupSide.Bottom);
            Motion.PopupRows(rows.Children.OfType<FrameworkElement>().ToList(), Motion.PopupSide.Bottom);
        }
    }

    /// <summary>True when the key was for the list, so the composer must not act on it.</summary>
    public bool Key(Windows.System.VirtualKey key)
    {
        if (!Shown) return false;
        switch (key)
        {
            case Windows.System.VirtualKey.Down:
                chosen = (chosen + 1) % shown.Count;
                Paint();
                return true;
            case Windows.System.VirtualKey.Up:
                chosen = (chosen + shown.Count - 1) % shown.Count;
                Paint();
                return true;
            case Windows.System.VirtualKey.Tab:
            case Windows.System.VirtualKey.Enter:
                Take(shown[chosen].Item);
                return true;
            case Windows.System.VirtualKey.Escape:
                Hide();
                return true;
            default:
                return false;
        }
    }

    private void Take(SlashItem item)
    {
        Hide();
        Picked?.Invoke(item);
    }

    private void Paint()
    {
        for (var i = 0; i < shown.Count; i++) shown[i].Button.Background = i == chosen ? Theme.Brush("AccentSoft") : new SolidColorBrush(Theme.Transparent);
        if (chosen < shown.Count) shown[chosen].Button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private Button Row(SlashItem item)
    {
        var glyph = item.Kind switch { SlashKind.Command => "", SlashKind.Skill => "", _ => Ui.GlyphDocument };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.Brush(item.Ready ? "Ink2" : "Faint"), VerticalAlignment = VerticalAlignment.Center });
        var words = new StackPanel();
        words.Children.Add(new TextBlock
        {
            Text = item.Kind == SlashKind.File ? item.Name : $"/{item.Name}",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.Brush(item.Ready ? "Ink" : "Faint"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (item.Description.Length > 0)
        {
            words.Children.Add(new TextBlock { Text = item.Description, FontSize = 11, Foreground = Theme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        }
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (item.State.Length > 0)
        {
            var state = Ui.Pill(item.State, item.Ready ? "Ok" : "Warn");
            Grid.SetColumn(state, 2);
            grid.Children.Add(state);
        }
        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0),
            // The composer keeps the focus: typing goes on while the list is up.
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        AutomationProperties.SetName(button, item.Kind == SlashKind.File ? item.Name : $"/{item.Name}");
        AutomationProperties.SetAutomationId(button, $"slash-{item.Name}");
        button.Click += (_, _) => Take(item);
        return button;
    }
}
