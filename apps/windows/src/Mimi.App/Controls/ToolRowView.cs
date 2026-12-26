using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.Core;
using Mimi.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace Mimi.App.Controls;

/// <summary>
/// A tool row of a streaming answer: name, what it was given, ✓ / ✗, and — on a click — its input and
/// output, each as text or as a foldable JSON tree. A to-do list or a failure starts open; the others
/// start closed. It opens as soon as there is an input, also while the tool still runs.
/// </summary>
public sealed class ToolRowView : ContentControl
{
    public static readonly DependencyProperty RowProperty =
        DependencyProperty.Register(nameof(Row), typeof(ToolRow), typeof(ToolRowView), new PropertyMetadata(null, (d, _) => ((ToolRowView)d).Build()));

    /// <summary>Rows are built again on every word of an answer: what the person opened or closed is kept here.</summary>
    private static readonly HashSet<string> Flipped = [];

    /// <summary>The next build is the one that opens the row: what it shows fades and slides in.</summary>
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
        var canOpen = row.HasInput || row.Output.Length > 0;

        var title = new TextBlock { FontSize = 12, Foreground = Brush("MimiInk2Brush"), TextTrimming = TextTrimming.CharacterEllipsis };
        title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = row.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (row.Risk is { Length: > 0 } risk) title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" {risk}", Foreground = Brush("MimiWarnBrush") });

        var words = new StackPanel();
        words.Children.Add(title);
        // A call with no arguments says nothing under its name (not a bare "{}").
        if (row.Arg.Trim() is not ("" or "{}" or "[]")) words.Children.Add(new TextBlock { Text = row.Arg, FontSize = 11, Foreground = Brush("MimiMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap });

        var chevron = new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 11, Foreground = Brush("MimiMutedBrush"), Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed };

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
            if (!canOpen) return;
            if (!Flipped.Remove(key)) Flipped.Add(key);
            reveal = !open;
            Build();
        };

        var body = new StackPanel();
        body.Children.Add(head);
        var justOpened = reveal;
        reveal = false;
        StackPanel? opened = null;
        if (open && canOpen)
        {
            var parts = new StackPanel { Spacing = 8, Padding = new Thickness(28, 0, 10, 8) };
            if (row.HasInput) parts.Children.Add(Part(Loc.T("chat.tool_input"), row.WholeInput, Loc.T("chat.copy_input")));
            if (row.Output.Length > 0) parts.Children.Add(Part(Loc.T("chat.tool_output"), row.Output, Loc.T("chat.copy_output")));
            else if (row.Running) parts.Children.Add(Part(Loc.T("chat.tool_output"), Loc.T("chat.tool_still_running"), null));
            body.Children.Add(parts);
            if (justOpened) opened = parts;
        }
        Content = new Border { Child = body, Background = Brush("MimiCodeBrush"), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 2) };
        // After the content is in place: the element has a visual only once it is part of this row.
        if (opened is not null) Motion.Reveal(opened);
    }

    /// <summary>One half of the opened row: its name, a Copy button, and the text (JSON drawn as a tree).</summary>
    private static FrameworkElement Part(string name, string text, string? copyName)
    {
        var stack = new StackPanel { Spacing = 3 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(new TextBlock { Text = name, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiMutedBrush"), VerticalAlignment = VerticalAlignment.Center });
        if (copyName is not null)
        {
            var copy = new Button
            {
                Content = Loc.T("common.copy"),
                FontSize = 11,
                Padding = new Thickness(8, 1, 8, 2),
                MinHeight = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = Brush("MimiMutedBrush"),
            };
            AutomationProperties.SetName(copy, copyName);
            copy.Click += (_, _) => Copy(text);
            head.Children.Add(copy);
        }
        stack.Children.Add(head);
        stack.Children.Add(new ScrollViewer
        {
            MaxHeight = 220,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new JsonView { Text = text },
        });
        return stack;
    }

    /// <summary>The part's raw text goes to the clipboard, not what the tree shows.</summary>
    private static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // another program holds the clipboard: say so instead of closing the app
            App.Instance?.Toast(Loc.T("chat.could_not_copy"));
        }
    }
}
