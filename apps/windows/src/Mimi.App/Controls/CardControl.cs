using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.App.Controls;

/// <summary>
/// A card of a message (packages/shared/src/cards.ts): the catalog of components this app knows, as the web's
/// feature-cards.js. A type that is not in the catalog, or data of the wrong shape, is drawn from the card's markdown
/// fallback, so an older app never shows an empty hole. Everything is built from text and a picture of the core's own
/// files; nothing from a card is parsed as markup, and no address from the card is opened.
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
            if (Cards.Comparison(card) is { } comparison) drawn = ComparisonTable(comparison);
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
    private static UIElement ComparisonTable(ComparisonCardData data)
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
            if (withPictures) column.Children.Add(Picture(item));
            column.Children.Add(Words(item.Name, bold: true));
            if (item.Price is not null) column.Children.Add(Words(item.Price, brush: Brush("MimiAccentTextBrush"), bold: true));
            if (item.Stars is not null) column.Children.Add(Words(item.Stars, 13, Brush("MimiWarnBrush")));
            grid.Children.Add(Cell(column, 0, i + 1, last: data.Rows.Count == 0));
        }
        for (var r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            var last = r == data.Rows.Count - 1;
            grid.Children.Add(Cell(Words(row.Label, 13, Brush("MimiMutedBrush")), r + 1, 0, label: true, last: last));
            for (var i = 0; i < data.Items.Count; i++) grid.Children.Add(Cell(Words(row.Values[i]), r + 1, i + 1, last: last));
        }
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid,
        };
        return new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            MaxWidth = 760,
            Child = scroller,
        };
    }

    /// <summary>The product's picture from the core's own files. Media is removed after a while: a picture that is gone leaves an empty frame, so the names stay level.</summary>
    private static UIElement Picture(ComparisonItem item)
    {
        var frame = new Border
        {
            Width = 130,
            Height = 130,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 5),
            Background = Brush("MimiCodeBrush"),
        };
        if (item.Image is null || App.Instance?.Images is not { } images)
        {
            frame.Background = null;
            frame.BorderBrush = Brush("MimiLineBrush");
            frame.BorderThickness = new Thickness(1);
            return frame;
        }
        var picture = new Image { Stretch = Stretch.Uniform };
        frame.Child = picture;
        _ = Load();
        return frame;

        async Task Load()
        {
            // Cards sit in a bubble at most ~680 DIP wide (WP4 S1).
            var scale = picture.XamlRoot?.RasterizationScale ?? 1.0;
            var bitmap = await images.Get(MimiApi.FilePath(item.Image), (int)Math.Ceiling(680 * scale));
            if (bitmap is not null) picture.Source = bitmap;
            else
            {
                frame.Child = null;
                frame.Background = null;
                frame.BorderBrush = Brush("MimiLineBrush");
                frame.BorderThickness = new Thickness(1);
            }
        }
    }
}
