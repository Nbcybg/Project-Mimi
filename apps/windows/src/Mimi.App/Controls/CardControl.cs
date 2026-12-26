using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Windows.Foundation;

namespace Mimi.App.Controls;

/// <summary>
/// A card of a message (packages/shared/src/cards.ts): the catalog of components this app knows, as the web's
/// feature-cards.js. A type that is not in the catalog, or data of the wrong shape, is drawn from the card's markdown
/// fallback, so an older app never shows an empty hole. Everything is built from text and a picture of the core's own
/// files; nothing from a card is parsed as markup, and no address from a card is opened by itself: a link or a
/// directions button opens one only when a person presses it.
/// </summary>
public sealed class CardControl : ContentControl
{
    public static readonly DependencyProperty CardProperty =
        DependencyProperty.Register(nameof(Card), typeof(CardView), typeof(CardControl), new PropertyMetadata(null, (d, _) => ((CardControl)d).Build()));

    public CardView? Card
    {
        get => (CardView?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private const double LabelWidth = 84;
    private const double ItemWidth = 150;

    /// <summary>Opens a coding session in the Workspace window; the app sets it.</summary>
    internal static Action<long>? OpenCodeSession { get; set; }

    /// <summary>Opens a side room of a chat (chat id, session id); the app sets it.</summary>
    internal static Action<long, long>? OpenSideSession { get; set; }

    public CardControl()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
    }

    private void Build()
    {
        var card = Card;
        if (card is null)
        {
            Content = null;
            return;
        }
        UIElement? drawn = null;
        try
        {
            if (Cards.Comparison(card) is { } comparison) drawn = ComparisonBox(comparison);
            else if (Cards.Places(card) is { } places) drawn = PlacesBox(places);
            else if (Cards.Report(card) is { } report) drawn = CodeReportBox(report);
            else if (Cards.Side(card) is { } side) drawn = SideSessionBox(side);
        }
        catch (Exception)
        {
            drawn = null;
        }
        Content = drawn ?? new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new MessageText { Text = card.Fallback, TextSize = Views.ChatView.ChatTextSize() },
        };
    }

    private static string StatusText(string status) => status switch
    {
        "finished" => Loc.T("chat.code_finished"),
        "failed" => Loc.T("chat.code_failed"),
        "stopped" => Loc.T("chat.code_stopped"),
        "waiting" => Loc.T("chat.code_waiting"),
        "paused" => Loc.T("chat.code_paused"),
        _ => status,
    };

    // The words of the report are the message itself; the card says which session and opens it.
    private static Border CodeReportBox(CodeReportCardData report)
    {
        var lines = new StackPanel { Spacing = 2, MaxWidth = 320 };
        lines.Children.Add(new TextBlock
        {
            Text = $"{StatusText(report.Status)} · {report.Title}",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (report.Folder.Length > 0)
        {
            var folder = new TextBlock { Text = report.Folder, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
            ToolTipService.SetToolTip(folder, report.Folder);
            lines.Children.Add(folder);
        }
        var open = new Button { Content = Loc.T("chat.code_open") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(open, "CodeReportOpen");
        open.Click += (_, _) => OpenCodeSession?.Invoke(report.CodeId);
        // One under the other: a narrow window keeps the button on it.
        var column = new StackPanel { Spacing = 8 };
        column.Children.Add(lines);
        column.Children.Add(open);
        return new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Child = column,
        };
    }

    // A side room the agent offered (or reported back from): its name, and a way into the room.
    private static Border SideSessionBox(SideSessionCardData side)
    {
        var lines = new StackPanel { Spacing = 2, MaxWidth = 320 };
        lines.Children.Add(new TextBlock
        {
            Text = side.Title.Length > 0 ? side.Title : Loc.T("chat.side_room"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (side.Kind == "report" && side.Round > 0)
        {
            lines.Children.Add(new TextBlock
            {
                Text = Loc.T("chat.side_report_round", ("round", side.Round)),
                FontSize = 12,
                Foreground = Brush("MimiMutedBrush"),
            });
        }
        var open = new Button { Content = Loc.T("chat.side_enter_room") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(open, "SideCardOpen");
        open.Click += (_, _) => OpenSideSession?.Invoke(side.ChatId, side.SessionId);
        // One under the other: a narrow window keeps the button on it.
        var column = new StackPanel { Spacing = 8 };
        column.Children.Add(lines);
        column.Children.Add(open);
        return new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Child = column,
        };
    }

    private static Border Cell(UIElement content, int row, int column, bool label = false, bool last = false)
    {
        var cell = new Border
        {
            Background = label ? Brush("MimiRaisedBrush") : null,
            BorderBrush = Brush("MimiLineSoftBrush"),
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
            Padding = new Thickness(12, 8, 12, 8),
            Child = content,
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        return cell;
    }

    private static TextBlock Words(string text, double size = 14, Brush? brush = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = brush ?? Brush("MimiInkBrush"),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    /// <summary>One column per product (picture, name, price, stars) and one row per property; scrolls sideways when narrow.</summary>
    /// <summary>
    /// The products side by side, or under each other in a window too narrow for two of them (a table there shows one
    /// product and hides the rest behind a sideways scroll). Decided by the window, since the bubble hugs its content.
    /// </summary>
    private static Border ComparisonBox(ComparisonCardData data)
    {
        var box = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            MaxWidth = 760,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "ComparisonCard");
        XamlRoot? root = null;
        bool? narrow = null;
        void Draw()
        {
            var now = root is not null && root.Size.Width < 600;
            if (now == narrow) return;
            narrow = now;
            var stack = new StackPanel();
            stack.Children.Add(now ? ComparisonList(data) : ComparisonTable(data));
            if (data.CheckedAt is { } checkedAt)
            {
                var words = Words(Loc.T("chat.card_checked", ("date", checkedAt.ToLocalTime().ToString("d MMM HH:mm", Loc.Culture))), 11, Brush("MimiMutedBrush"));
                words.Margin = new Thickness(12, 6, 12, 8);
                stack.Children.Add(words);
            }
            box.Child = stack;
        }
        void Resized(XamlRoot sender, XamlRootChangedEventArgs args) => Draw();
        box.Loaded += (_, _) =>
        {
            if (root is not null) root.Changed -= Resized;
            root = box.XamlRoot;
            if (root is not null) root.Changed += Resized;
            Draw();
        };
        box.Unloaded += (_, _) =>
        {
            if (root is not null) root.Changed -= Resized;
            root = null;
        };
        return box;
    }

    /// <summary>One product under the other: picture on the left, what is known about it on the right, its own values below.</summary>
    private static StackPanel ComparisonList(ComparisonCardData data)
    {
        var withPictures = data.Items.Any(item => item.Image is not null);
        var list = new StackPanel();
        for (var i = 0; i < data.Items.Count; i++)
        {
            var item = data.Items[i];
            var head = new Grid { ColumnSpacing = 10 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (withPictures) head.Children.Add(item.Image is null ? NoPicture(0.8) : Picture(item, 0.8));
            var facts = new StackPanel { Spacing = 3 };
            AddFacts(facts, item);
            if (item.ImageSource is not null) facts.Children.Add(Words(item.ImageSource, 11, Brush("MimiMutedBrush")));
            Grid.SetColumn(facts, 1);
            head.Children.Add(facts);
            var entry = new StackPanel { Spacing = 4 };
            entry.Children.Add(head);
            foreach (var row in data.Rows)
            {
                var line = new Grid { ColumnSpacing = 8 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.Children.Add(Words(row.Label, 13, Brush("MimiMutedBrush")));
                var value = Words(row.Values[i], 13);
                Grid.SetColumn(value, 1);
                line.Children.Add(value);
                entry.Children.Add(line);
            }
            list.Children.Add(new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                BorderBrush = Brush("MimiLineBrush"),
                BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0),
                Child = entry,
            });
        }
        return list;
    }

    private static void AddFacts(StackPanel column, ComparisonItem item)
    {
        column.Children.Add(Words(item.Name, bold: true));
        if (item.Price is not null) column.Children.Add(Words(item.Price, brush: Brush("MimiAccentTextBrush"), bold: true));
        if (item.Stars is not null) column.Children.Add(Words(item.Stars, 13, Brush("MimiWarnBrush")));
        if (item.Budget == "within") column.Children.Add(Badge(Loc.T("chat.card_within_budget"), Brush("MimiOkBrush")));
        else if (item.Budget == "over") column.Children.Add(Badge(Loc.T("chat.card_over_budget", ("amount", item.OverBy ?? "")), Brush("MimiWarnBrush")));
        if (item.Url is not null) column.Children.Add(ShopLink(item));
    }

    private static ScrollViewer ComparisonTable(ComparisonCardData data)
    {
        var grid = new Grid { MinWidth = LabelWidth + data.Items.Count * ItemWidth };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        foreach (var _ in data.Items) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = ItemWidth });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var _ in data.Rows) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var withPictures = data.Items.Any(item => item.Image is not null);
        grid.Children.Add(Cell(new TextBlock(), 0, 0, label: true, last: data.Rows.Count == 0));
        for (var i = 0; i < data.Items.Count; i++)
        {
            var item = data.Items[i];
            var column = new StackPanel { Spacing = 3 };
            // One column without a picture beside one with a picture says so, instead of a silent empty frame.
            if (withPictures) column.Children.Add(item.Image is null ? NoPicture() : Picture(item));
            if (item.ImageSource is not null) column.Children.Add(Words(item.ImageSource, 11, Brush("MimiMutedBrush")));
            AddFacts(column, item);
            grid.Children.Add(Cell(column, 0, i + 1, last: data.Rows.Count == 0));
        }
        for (var r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            var last = r == data.Rows.Count - 1;
            grid.Children.Add(Cell(Words(row.Label, 13, Brush("MimiMutedBrush")), r + 1, 0, label: true, last: last));
            for (var i = 0; i < data.Items.Count; i++) grid.Children.Add(Cell(Words(row.Values[i]), r + 1, i + 1, last: last));
        }
        return SidewaysScroll.Of(grid);
    }

    private static Border Badge(string text, Brush brush) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(8),
        BorderBrush = brush,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6, 1, 6, 1),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = brush },
    };

    /// <summary>The shop's page as a link: the app opens it only when the person presses it.</summary>
    private static HyperlinkButton ShopLink(ComparisonItem item)
    {
        var link = new HyperlinkButton
        {
            Content = item.Shop ?? new Uri(item.Url!).Host,
            NavigateUri = new Uri(item.Url!),
            Padding = new Thickness(0),
            FontSize = 12,
        };
        ToolTipService.SetToolTip(link, item.Url);
        return link;
    }

    private const double PictureWidth = 150;
    private const double PictureHeight = 130;

    /// <summary>The product's picture from the core's own files. Media is removed after a while: a picture that is gone leaves an empty frame, so the names stay level.</summary>
    private static UIElement Picture(ComparisonItem item, double scale = 1)
    {
        var frame = new Border
        {
            Width = PictureWidth * scale,
            Height = PictureHeight * scale,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        if (item.Image is null || App.Instance?.Images is null)
        {
            frame.Background = null;
            frame.BorderBrush = Brush("MimiLineBrush");
            frame.BorderThickness = new Thickness(1);
            return frame;
        }
        var picture = new Image { Stretch = Stretch.Uniform };
        frame.Child = picture;
        _ = Load(item.Image);
        return frame;

        async Task Load(string id)
        {
            // Cards sit in a bubble at most ~680 DIP wide (WP4 S1).
            if (await LoadAttachment(picture, id, 680)) return;
            frame.Child = null;
            frame.Background = null;
            frame.BorderBrush = Brush("MimiLineBrush");
            frame.BorderThickness = new Thickness(1);
        }
    }

    /// <summary>The empty frame of a product that has no picture, beside ones that have: it says so.</summary>
    private static UIElement NoPicture(double scale = 1) => new Border
    {
        Width = PictureWidth * scale,
        Height = PictureHeight * scale,
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(8),
        Margin = new Thickness(0, 0, 0, 5),
        Background = new SolidColorBrush(Microsoft.UI.Colors.White),
        BorderBrush = Brush("MimiLineBrush"),
        BorderThickness = new Thickness(1),
        Child = new TextBlock
        {
            Text = Loc.T("chat.card_no_picture"),
            FontSize = 11,
            Foreground = Brush("MimiMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    // Every picture of a card is a file of the core's own server, fetched at the size it is drawn.
    private static async Task<bool> LoadAttachment(Image picture, string id, double width)
    {
        if (App.Instance?.Images is not { } images) return false;
        var scale = picture.XamlRoot?.RasterizationScale ?? 1.0;
        var bitmap = await images.Get(MimiApi.FilePath(id), (int)Math.Ceiling(width * scale));
        if (bitmap is null) return false;
        picture.Source = bitmap;
        return true;
    }

    /// <summary>A map of the places over the numbered list, every place with a way to its directions.</summary>
    private static Border PlacesBox(PlacesCardData data)
    {
        var column = new StackPanel { Spacing = 8, MaxWidth = 640 };
        column.Children.Add(data.Map is { } map
            ? PlacesMap(map)
            : Words(Loc.T("chat.place_no_map"), 12, Brush("MimiMutedBrush")));
        foreach (var item in data.Items) column.Children.Add(PlaceRow(item));
        var box = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Child = column,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "PlacesCard");
        return box;
    }

    /// <summary>
    /// The stored tiles laid in the frame the core measured, pins over them, scaled down to fit the bubble
    /// (the frame may be far bigger) and cut at its edge, since a tile may hang over it.
    /// </summary>
    private static Viewbox PlacesMap(PlacesMapData map)
    {
        var frame = new Grid
        {
            Width = map.Width,
            Height = map.Height,
            Background = Brush("MimiRaisedBrush"),
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, map.Width, map.Height) },
        };
        var tiles = new Canvas { Width = map.Width, Height = map.Height };
        frame.Children.Add(tiles);
        foreach (var tile in map.Tiles)
        {
            var picture = new Image { Width = map.TileSize, Height = map.TileSize, Stretch = Stretch.Uniform };
            Canvas.SetLeft(picture, tile.X);
            Canvas.SetTop(picture, tile.Y);
            tiles.Children.Add(picture);
            _ = LoadAttachment(picture, tile.Image, map.TileSize);
        }
        // The map shrinks to fit a narrow bubble; what must be read on it (pins, who made the map) keeps its size.
        var readable = new List<UIElement>();
        // The pins come after the tiles: they are on top of them.
        var pins = new Canvas { Width = map.Width, Height = map.Height };
        frame.Children.Add(pins);
        foreach (var pin in map.Pins)
        {
            var mark = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = Brush("MimiAccentBrush"),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
                BorderThickness = new Thickness(2),
                Child = new TextBlock
                {
                    Text = pin.N.ToString(CultureInfo.InvariantCulture),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(mark, $"PlacePin-{pin.N}");
            // The point of the pin is the place itself: the round head sits above it.
            Canvas.SetLeft(mark, pin.X - 11);
            Canvas.SetTop(mark, pin.Y - 22);
            // Pins close together: the first of the list lies on top.
            Canvas.SetZIndex(mark, 100 - (int)Math.Min(pin.N, 99));
            mark.RenderTransformOrigin = new Point(0.5, 1);
            readable.Add(mark);
            pins.Children.Add(mark);
        }
        var credit = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            RenderTransformOrigin = new Point(1, 1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(0, 0, 4, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = map.Attribution, FontSize = 10, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) },
        };
        readable.Add(credit);
        frame.Children.Add(credit);
        var view = new Viewbox { Stretch = Stretch.Uniform, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Child = frame };
        view.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            var back = Math.Max(1, map.Width / e.NewSize.Width);
            foreach (var part in readable) part.RenderTransform = new ScaleTransform { ScaleX = back, ScaleY = back };
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(view, "PlacesMap");
        return view;
    }

    /// <summary>One place of the list: its number and name, what is known about it, and a button to its directions.</summary>
    private static UIElement PlaceRow(PlaceItemData item)
    {
        var row = new StackPanel { Spacing = 3 };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = Brush("MimiAccentBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = item.N.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var title = new StackPanel { Spacing = 1 };
        title.Children.Add(Words(item.Name, bold: true));
        if (item.Address is not null) title.Children.Add(Words(item.Address, 12, Brush("MimiMutedBrush")));
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        row.Children.Add(head);
        var details = new List<string>();
        if (PlaceCategories.Name(item.Category) is { } kind) details.Add(kind);
        if (item.Hours is not null) details.Add(item.Hours);
        if (item.Phone is not null) details.Add(item.Phone);
        if (item.Stars is not null) details.Add(item.Stars);
        if (item.Distance is { } metres)
            details.Add(metres < 1000
                ? Loc.T("chat.place_metres", ("n", metres.ToString("0", CultureInfo.InvariantCulture)))
                : Loc.T("chat.place_kilometres", ("n", (metres / 1000).ToString("0.0", CultureInfo.InvariantCulture))));
        if (details.Count > 0) title.Children.Add(Words(string.Join(" · ", details), 12, Brush("MimiMutedBrush")));
        var directions = new Button
        {
            Content = Loc.T("chat.place_directions"),
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(directions, $"PlaceDirections-{item.N}");
        directions.Click += async (_, _) =>
        {
            // The numbers of the address are always written the same way, whatever the language.
            var lat = item.Lat.ToString("0.######", CultureInfo.InvariantCulture);
            var lon = item.Lon.ToString("0.######", CultureInfo.InvariantCulture);
            await Windows.System.Launcher.LaunchUriAsync(new Uri($"https://www.google.com/maps/dir/?api=1&destination={lat},{lon}"));
        };
        Grid.SetColumn(directions, 2);
        head.Children.Add(directions);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(row, $"PlaceRow-{item.N}");
        return row;
    }
}
