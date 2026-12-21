using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.Core.ViewModels;

namespace Mimi.App.Controls;

/// <summary>
/// A tool row of a streaming answer: name, what it was given, ✓ / ✗, and — on a click — what it gave back.
/// A to-do list or a failure starts open; the others start closed.
/// </summary>
public sealed class ToolRowView : ContentControl
{
    public static readonly DependencyProperty RowProperty =
        DependencyProperty.Register(nameof(Row), typeof(ToolRow), typeof(ToolRowView), new PropertyMetadata(null, (d, _) => ((ToolRowView)d).Build()));

    /// <summary>Rows are built again on every word of an answer: what the person opened or closed is kept here.</summary>
    private static readonly HashSet<string> Flipped = [];

    private const int Shown = 8000;

    /// <summary>The next build is the one that opens the row: its output fades and slides in.</summary>
    private bool reveal;

    public ToolRowView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        IsTabStop = false;
    }

    public ToolRow? Row
    {
        get => (ToolRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private void Build()
    {
        if (Row is not { } row)
        {
            Content = null;
            return;
        }
        var key = row.Id.Length > 0 ? row.Id : $"{row.Name} {row.Arg}";
        var open = (row.IsChecklist || row.Ok == false) != Flipped.Contains(key);

        var title = new TextBlock { FontSize = 12, Foreground = Brush("MimiInk2Brush"), TextTrimming = TextTrimming.CharacterEllipsis };
        title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = row.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (row.Risk is { Length: > 0 } risk) title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" {risk}", Foreground = Brush("MimiWarnBrush") });

        var words = new StackPanel();
        words.Children.Add(title);
        words.Children.Add(new TextBlock { Text = row.Arg, FontSize = 11, Foreground = Brush("MimiMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap });

        var chevron = new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 11, Foreground = Brush("MimiMutedBrush"), Visibility = row.Output.Length > 0 ? Visibility.Visible : Visibility.Collapsed };

        var line = new Grid { ColumnSpacing = 6 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(new TextBlock { Text = row.Mark, Foreground = Brush(row.Ok == false ? "MimiBadBrush" : "MimiOkBrush"), FontFamily = new FontFamily("Segoe UI Symbol") });
        Grid.SetColumn(words, 1);
        line.Children.Add(words);
        Grid.SetColumn(chevron, 2);
        line.Children.Add(chevron);

        var head = new Button
        {
            Content = line,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
        };
        AutomationProperties.SetName(head, $"{row.Name} {row.Mark}");
        head.Click += (_, _) =>
        {
            if (!Flipped.Remove(key)) Flipped.Add(key);
            reveal = !open;
            Build();
        };

        var body = new StackPanel();
        body.Children.Add(head);
        var justOpened = reveal;
        reveal = false;
        ScrollViewer? opened = null;
        if (open && row.Output.Length > 0)
        {
            var output = new ScrollViewer
            {
                MaxHeight = 220,
                Padding = new Thickness(28, 0, 10, 8),
                Content = new TextBlock
                {
                    Text = row.Output.Length > Shown ? row.Output[..Shown] + "…" : row.Output,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    Foreground = Brush("MimiInk2Brush"),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
            };
            body.Children.Add(output);
            if (justOpened) opened = output;
        }
        Content = new Border { Child = body, Background = Brush("MimiCodeBrush"), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 2) };
        // After the content is in place: the element has a visual only once it is part of this row.
        if (opened is not null) Motion.Reveal(opened);
    }
}
