using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Mimi.Core.Chat;

namespace Mimi.App.Controls;

/// <summary>
/// One half of an open tool row (its input or its output): JSON as a foldable tree, anything else as
/// plain wrapped text. What is drawn stops at <see cref="JsonOutline.Limit"/> characters with a "show all"
/// link, and a long string opens in full from its own link.
/// </summary>
public sealed class JsonView : ContentControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(JsonView), new PropertyMetadata("", (d, _) => ((JsonView)d).Build()));

    /// <summary>The tree nodes folded by hand, by path ("0.1.2"); the first two levels start open.</summary>
    private readonly HashSet<string> flipped = [];

    /// <summary>Long strings opened in full, by path.</summary>
    private readonly HashSet<string> whole = [];

    /// <summary>The person asked for the rest of a part past the cap.</summary>
    private bool showAll;

    public JsonView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        IsTabStop = false;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static FontFamily Mono => new("Cascadia Mono, Consolas");

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private static SolidColorBrush Clear() => new(Microsoft.UI.Colors.Transparent);

    private void Build()
    {
        var outline = JsonOutline.Parse(Text);
        var stack = new StackPanel { Spacing = 2 };
        var limit = showAll ? int.MaxValue : JsonOutline.Limit;
        if (outline.Root is { } root)
        {
            var (rows, cut) = JsonOutline.Rows(root, IsOpen, limit);
            foreach (var row in rows) stack.Children.Add(row.Node.Folds ? Line(row) : Value(row));
            if (cut) stack.Children.Add(More());
        }
        else
        {
            var (shown, cut) = JsonOutline.Cut(Text ?? "", limit);
            stack.Children.Add(new TextBlock
            {
                Text = shown,
                FontFamily = Mono,
                FontSize = 12,
                Foreground = Brush("MimiInk2Brush"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
            if (cut) stack.Children.Add(More());
        }
        Content = stack;
    }

    private bool IsOpen(JsonOutlineNode node, int depth) => JsonOutline.OpenByDefault(depth) != flipped.Contains(node.Path);

    /// <summary>An object or array line: a chevron that folds it, its name and how many entries it has.</summary>
    private FrameworkElement Line(JsonOutlineRow row)
    {
        var node = row.Node;
        var open = IsOpen(node, row.Depth);
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        words.Children.Add(new TextBlock
        {
            Text = node.Label,
            FontFamily = Mono,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("MimiAccentTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        words.Children.Add(new TextBlock
        {
            Text = node.Shape,
            FontFamily = Mono,
            FontSize = 12,
            Foreground = Brush("MimiMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var head = new Button
        {
            Content = new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 10, Foreground = Brush("MimiMutedBrush"), VerticalAlignment = VerticalAlignment.Center },
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Clear(),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 1, 2, 1),
            MinHeight = 0,
        };
        AutomationProperties.SetName(head, $"{node.Label}{node.Shape} {Loc.T(open ? "chat.fold" : "chat.unfold")}".Trim());
        head.Click += (_, _) =>
        {
            if (!flipped.Remove(node.Path)) flipped.Add(node.Path);
            Build();
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(row.Depth * 14, 0, 0, 0) };
        line.Children.Add(head);
        line.Children.Add(words);
        return line;
    }

    /// <summary>A value line: its name, its text (wrapped, selectable), and a link for a long string.</summary>
    private FrameworkElement Value(JsonOutlineRow row)
    {
        var node = row.Node;
        var opened = whole.Contains(node.Path);
        var text = new TextBlock
        {
            FontFamily = Mono,
            FontSize = 12,
            Foreground = Brush("MimiInk2Brush"),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = node.IsLongString && !opened ? 6 : 0,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(row.Depth * 14 + 14, 0, 0, 0),
        };
        if (node.Label.Length > 0)
            text.Inlines.Add(new Run { Text = node.Label, FontWeight = FontWeights.SemiBold, Foreground = Brush("MimiAccentTextBrush") });
        text.Inlines.Add(new Run { Text = row.Text });
        if (!node.IsLongString || row.Cut) return text;
        var stack = new StackPanel();
        stack.Children.Add(text);
        var link = new HyperlinkButton
        {
            Content = Loc.T(opened ? "chat.show_less" : "chat.open_in_full"),
            FontSize = 11,
            Padding = new Thickness(0),
            MinHeight = 0,
            Margin = new Thickness(row.Depth * 14 + 14, 0, 0, 0),
        };
        link.Click += (_, _) =>
        {
            if (!whole.Remove(node.Path)) whole.Add(node.Path);
            Build();
        };
        stack.Children.Add(link);
        return stack;
    }

    /// <summary>The link that draws the rest of a part past the cap.</summary>
    private FrameworkElement More()
    {
        var link = new HyperlinkButton { Content = Loc.T("chat.show_all"), FontSize = 11, Padding = new Thickness(0), MinHeight = 0 };
        link.Click += (_, _) =>
        {
            showAll = true;
            Build();
        };
        return link;
    }
}
