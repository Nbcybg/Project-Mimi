using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>
/// The Hub in a narrow (upright) window: its parts as cards, two across under headings, instead of three rows of tabs.
/// A card opens its part, Back returns to the cards. A wide window keeps the tabs.
/// </summary>
public sealed partial class ManagePage
{
    private const double CardsBelow = 700;

    // The Hub only; the other pages with tabs have few enough to stay as they are.
    private bool cards;
    // The window opens upright; the first layout corrects this when it is wide.
    private bool narrow = true;
    private bool inCards = true;
    private FrameworkElement? cardsView;

    private bool ShowsCards => cards && narrow;

    private static readonly Dictionary<string, (string Glyph, uint Colour)> CardLook = new()
    {
        ["models"] = ("\uE950", 0x7B6CF6),
        ["skills"] = ("\uE82D", 0xF29D38),
        ["hooks"] = ("\uE71B", 0x35B0A7),
        ["channels"] = ("\uE8BD", 0x4C8DF6),
        ["team"] = ("\uE716", 0xE86A92),
        ["nodes"] = ("\uE90F", 0x6C7A92),
        ["triggers"] = ("\uE945", 0xF2C037),
        ["search"] = ("\uE721", 0x3E8EDE),
        ["accounts"] = ("\uE77B", 0x4FAE6A),
        ["secrets"] = ("\uE8D7", 0xD9825B),
        ["knowledge"] = ("\uE8F1", 0x5C9EDB),
        ["wardrobe"] = ("\uE790", 0xB866D6),
        ["backgrounds"] = ("\uEB9F", 0x3FA7C4),
        ["packs"] = ("\uE7B8", 0xA98A5E),
    };

    // Read each time the cards are drawn, so a language change shows.
    private static (string Heading, string[] Keys)[] CardGroups =>
    [
        (Loc.T("manage.group_abilities"), ["models", "skills", "nodes", "triggers", "hooks"]),
        (Loc.T("manage.group_connections"), ["search", "accounts", "channels", "secrets"]),
        (Loc.T("manage.group_knowledge"), ["knowledge", "team"]),
        (Loc.T("manage.group_look"), ["wardrobe", "backgrounds", "packs"]),
    ];

    private void UseCards()
    {
        cards = true;
        SizeChanged += (_, args) =>
        {
            var now = args.NewSize.Width < CardsBelow;
            if (now == narrow) return;
            narrow = now;
            if (ShowsCards && inCards) ShowCards();
            else Select(current);
        };
    }

    private void ShowCards()
    {
        inCards = true;
        tabBar.Visibility = Visibility.Collapsed;
        lookups.Refresh();

        // Under headings, so the parts read as four groups instead of one wall of cards.
        var stack = new StackPanel { Spacing = 8, Padding = new Thickness(12, 4, 16, 24) };
        var left = tabs.ToList();
        var index = 0;
        foreach (var (heading, keys) in CardGroups.Append((Loc.T("manage.group_other"), left.Select(tab => tab.Key).ToArray())))
        {
            var members = keys.Select(key => left.FirstOrDefault(tab => tab.Key == key)).OfType<PageTab>().ToList();
            if (members.Count == 0) continue;
            left.RemoveAll(members.Contains);
            stack.Children.Add(new TextBlock { Text = heading, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiMutedBrush"), Margin = new Thickness(4, index++ == 0 ? 0 : 8, 0, 0) });
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < members.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var card = HubCard(members[i]);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                grid.Children.Add(card);
            }
            Controls.Motion.Stagger(grid);
            stack.Children.Add(grid);
        }
        cardsView = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Content = cardsView;
    }

    private Button HubCard(PageTab tab)
    {
        var (glyph, rgb) = CardLook.TryGetValue(tab.Key, out var look) ? look : ("\uE10C", 0x7B6CF6u);
        var colour = ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        var inside = new Grid { ColumnSpacing = 10 };
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x33, colour.R, colour.G, colour.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = new SolidColorBrush(colour) },
        };
        inside.Children.Add(tile);
        var name = new TextBlock
        {
            Text = tab.Label,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("MimiInkBrush"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        inside.Children.Add(name);

        var card = new Button
        {
            Content = inside,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12, 8, 10, 8),
            CornerRadius = new CornerRadius(16),
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
        };
        ToolTipService.SetToolTip(card, tab.Lead);
        AutomationProperties.SetAutomationId(card, $"hubcard-{tab.Key}");
        AutomationProperties.SetName(card, tab.Label);
        card.Click += (_, _) => Select(tab);
        Controls.Motion.Lift(card);
        return card;
    }
}
