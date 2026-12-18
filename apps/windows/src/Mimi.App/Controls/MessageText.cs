using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Windows.ApplicationModel.DataTransfer;
using MessageFormat = Mimi.Core.Protocol.MessageFormat;
using MBlock = Mimi.Core.Protocol.Block;
using MSpan = Mimi.Core.Protocol.Span;

namespace Mimi.App.Controls;

/// <summary>
/// Message text the way the web shows it (api-contract.md B.2): ``` blocks, `code`, **bold**, *actions*,
/// links (open in the browser) and @mentions — plain text otherwise, never HTML. Selectable.
/// </summary>
public sealed class MessageText : ContentControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(MessageText), new PropertyMetadata("", (control, _) => ((MessageText)control).Build()));

    public static readonly DependencyProperty TextBrushProperty =
        DependencyProperty.Register(nameof(TextBrush), typeof(Brush), typeof(MessageText), new PropertyMetadata(null, (control, _) => ((MessageText)control).Build()));

    public static readonly DependencyProperty TextSizeProperty =
        DependencyProperty.Register(nameof(TextSize), typeof(double), typeof(MessageText), new PropertyMetadata(14.0, (control, _) => ((MessageText)control).Build()));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The colour of the words (the user's bubble is light on the character screen).</summary>
    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    /// <summary>The chat's text size (0/1/2 in the chat setting), applied to every block.</summary>
    public double TextSize
    {
        get => (double)GetValue(TextSizeProperty);
        set => SetValue(TextSizeProperty, value);
    }

    /// <summary>The text the person highlighted in this message (code blocks included), for "copy selection".</summary>
    public string SelectedText => Content is Panel panel ? SelectionIn(panel) : "";

    /// <summary>Looks through the blocks, and through the lists and tables inside them.</summary>
    private static string SelectionIn(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            switch (child)
            {
                case RichTextBlock rich when rich.SelectedText.Length > 0: return rich.SelectedText;
                case TextBlock block when block.SelectedText.Length > 0: return block.SelectedText;
                case Border { Child: ScrollViewer { Content: TextBlock code } } when code.SelectedText.Length > 0: return code.SelectedText;
                case Border { Child: RichTextBlock cell } when cell.SelectedText.Length > 0: return cell.SelectedText;
                case Panel inner:
                    var found = SelectionIn(inner);
                    if (found.Length > 0) return found;
                    break;
            }
        }
        return "";
    }

    public MessageText()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    private Action<MenuFlyout, string>? fillMenu;

    /// <summary>
    /// Fills the right-click menu of the words (and, as the second argument, what is highlighted). Without it the
    /// words keep the app's plain Copy / Select all menu; with it a message's text opens the message's own actions.
    /// </summary>
    public Action<MenuFlyout, string>? FillMenu
    {
        get => fillMenu;
        set
        {
            fillMenu = value;
            if (Content is Panel panel) ApplyMenu(panel);
        }
    }

    private void ApplyMenu(Panel panel)
    {
        foreach (var child in panel.Children) ApplyMenu(child);
    }

    private void ApplyMenu(UIElement child)
    {
        if (fillMenu is null) return;
        switch (child)
        {
            case RichTextBlock rich: rich.ContextFlyout = MessageMenu(); break;
            case Border { Child: ScrollViewer { Content: TextBlock code } }: code.ContextFlyout = MessageMenu(); break;
            case Border { Child: RichTextBlock cell }: cell.ContextFlyout = MessageMenu(); break;
            case Panel inner: ApplyMenu(inner); break;
        }
    }

    private MenuFlyout MessageMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            fillMenu?.Invoke(flyout, SelectedText);
        };
        return flyout;
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private Brush Ink => TextBrush ?? Brush("MimiInkBrush");

    /// <summary>The blocks drawn so far, with the element each one made: a finished block is kept as it is.</summary>
    private readonly List<(MBlock Block, UIElement Element)> built = [];
    private StackPanel? builtPanel;
    private double builtSize = double.NaN;
    private Brush? builtBrush;

    private void Build()
    {
        if (builtPanel is not { } panel || !ReferenceEquals(Content, panel))
        {
            panel = new StackPanel { Spacing = 6 };
            Content = panel;
            builtPanel = panel;
            built.Clear();
        }
        if (builtSize != TextSize || !ReferenceEquals(builtBrush, TextBrush))
        {
            // The size or the colour changed: every block is drawn again.
            panel.Children.Clear();
            built.Clear();
            builtSize = TextSize;
            builtBrush = TextBrush;
        }
        var blocks = MessageFormat.Blocks(Text ?? "");
        // While an answer streams only the last (open) block changes: everything before it is reused.
        var keep = MessageFormat.CommonPrefix(built.Select(entry => entry.Block).ToList(), blocks);
        for (var i = panel.Children.Count - 1; i >= keep; i--) panel.Children.RemoveAt(i);
        built.RemoveRange(keep, built.Count - keep);
        for (var i = keep; i < blocks.Count; i++)
        {
            var element = Element(blocks[i]);
            panel.Children.Add(element);
            built.Add((blocks[i], element));
            ApplyMenu(element);
        }
    }

    /// <summary>The control that draws one block of the message.</summary>
    private UIElement Element(MBlock block)
    {
        if (block is MBlock.Code code)
        {
            var framed = new Grid(); // a panel, so the selection and the right-click menu are still found inside
            framed.Children.Add(new Border
            {
                Background = Brush("MimiCodeBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 36, 8),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = new TextBlock
                    {
                        Text = code.Text,
                        FlowDirection = FlowDirection.LeftToRight,
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = Math.Max(9, TextSize - 1.5),
                        IsTextSelectionEnabled = true,
                        Foreground = Ink,
                    },
                },
            });
            framed.Children.Add(CopyButton(code.Text));
            return framed;
        }
        return block switch
        {
            MBlock.Heading heading => Rich(heading.Spans, TextSize + (heading.Level <= 1 ? 6 : heading.Level == 2 ? 4 : heading.Level == 3 ? 2 : 1), FontWeights.SemiBold),
            MBlock.Bullets bullets => BuildList(bullets),
            MBlock.Table table => BuildTable(table),
            _ => Rich(((MBlock.Paragraph)block).Spans, TextSize),
        };
    }

    /// <summary>The corner of a code block: the whole block to the clipboard, with a tick to say it went.</summary>
    private static Button CopyButton(string code)
    {
        var icon = new FontIcon { Glyph = "\uE8C8", FontSize = 12 };
        var button = new Button
        {
            Content = icon,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 3, 0),
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 0,
            MinHeight = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = Brush("MimiMutedBrush"),
        };
        ToolTipService.SetToolTip(button, Loc.T("chat.copy_code"));
        AutomationProperties.SetName(button, Loc.T("chat.copy_code"));
        button.Click += async (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(code);
            try
            {
                Clipboard.SetContent(package);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return; // another program holds the clipboard
            }
            icon.Glyph = "\uE73E";
            await Task.Delay(1500);
            icon.Glyph = "\uE8C8";
        };
        return button;
    }

    /// <summary>One paragraph of spans as selectable text; ==highlighted== words get a tinted background.</summary>
    private RichTextBlock Rich(IReadOnlyList<MSpan> spans, double size, Windows.UI.Text.FontWeight? weight = null)
    {
        var text = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Ink, FontSize = size };
        if (weight is { } fixedWeight) text.FontWeight = fixedWeight;
        var paragraph = new Paragraph();
        var marks = new List<TextRange>();
        var offset = 0;
        void Put(Inline inline, string shown, bool mark = false)
        {
            paragraph.Inlines.Add(inline);
            if (mark) marks.Add(new TextRange { StartIndex = offset, Length = shown.Length });
            offset += shown.Length;
        }
        foreach (var span in spans)
        {
            switch (span)
            {
                case MSpan.Code inline:
                    Put(new Run { Text = inline.Text, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("MimiAccentTextBrush") }, inline.Text);
                    break;
                case MSpan.Bold bold:
                    Put(new Run { Text = bold.Text, FontWeight = FontWeights.SemiBold }, bold.Text);
                    break;
                case MSpan.Action action:
                    Put(new Run { Text = action.Text, FontStyle = Windows.UI.Text.FontStyle.Italic, Foreground = Brush("MimiActBrush") }, action.Text);
                    break;
                case MSpan.Link link when Uri.TryCreate(link.Url, UriKind.Absolute, out var url):
                    var hyperlink = new Hyperlink { NavigateUri = url, Foreground = Brush("MimiInfoBrush") };
                    hyperlink.Inlines.Add(new Run { Text = link.Url });
                    Put(hyperlink, link.Url);
                    break;
                case MSpan.Mention mention:
                    Put(new Run { Text = mention.Text, Foreground = Brush("MimiAccentTextBrush"), FontWeight = FontWeights.SemiBold }, mention.Text);
                    break;
                case MSpan.Highlight highlight:
                    Put(new Run { Text = highlight.Text }, highlight.Text, mark: true);
                    break;
                default:
                    Put(new Run { Text = span.Text }, span.Text);
                    break;
            }
        }
        text.Blocks.Add(paragraph);
        if (marks.Count > 0)
        {
            // A soft blue that reads on both the dark and the light theme.
            var highlighter = new TextHighlighter { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0x3B, 0x82, 0xF6)) };
            foreach (var range in marks) highlighter.Ranges.Add(range);
            text.TextHighlighters.Add(highlighter);
        }
        return text;
    }

    private StackPanel BuildList(MBlock.Bullets list)
    {
        var panel = new StackPanel { Spacing = 3 };
        for (var index = 0; index < list.Items.Count; index++)
        {
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = list.Ordered ? $"{list.Start + index}." : "•", Foreground = Ink, FontSize = TextSize, MinWidth = list.Ordered ? 20 : 10 });
            var body = Rich(list.Items[index], TextSize);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            panel.Children.Add(row);
        }
        return panel;
    }

    private Grid BuildTable(MBlock.Table table)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var _ in table.Header) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 56 });
        var size = Math.Max(9, TextSize - 0.5);
        void Cell(int row, int column, IReadOnlyList<MSpan> spans, bool head)
        {
            var border = new Border
            {
                BorderBrush = Brush("MimiLineBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = head ? Brush("MimiCodeBrush") : null,
                Padding = new Thickness(8, 6, 8, 6),
                Child = Rich(spans, size, head ? FontWeights.SemiBold : null),
            };
            Grid.SetRow(border, row);
            Grid.SetColumn(border, column);
            grid.Children.Add(border);
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var column = 0; column < table.Header.Count; column++) Cell(0, column, table.Header[column], head: true);
        for (var row = 0; row < table.Rows.Count; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var column = 0; column < table.Header.Count; column++) Cell(row + 1, column, table.Rows[row][column], head: false);
        }
        return grid;
    }
}
