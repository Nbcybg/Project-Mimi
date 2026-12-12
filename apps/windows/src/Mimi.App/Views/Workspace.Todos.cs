using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core.Chat;

namespace Mimi.App.Views;

/// <summary>
/// The agent's task list, in a box between the conversation and the message box: a turning ring for the step it is
/// on, a dashed circle for what waits, a tick for what is done.
/// </summary>
internal sealed partial class Workspace
{
    private readonly Border todoBox = new()
    {
        Margin = new Thickness(14, 0, 14, 6),
        MaxWidth = 900,
        CornerRadius = new CornerRadius(14),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(14, 10, 14, 10),
        Visibility = Visibility.Collapsed,
    };

    private string todosShown = "";

    private void PaintTodos(CodeTimeline? timeline)
    {
        var todos = timeline is null ? [] : CodeTodos.Of(timeline.Lines());
        // While a question waits for its answer the agent is not working, so nothing turns.
        var working = timeline is { Busy: true, PermissionList.Count: 0, QuestionList.Count: 0 };
        // Built again only when something changed: a new ring on every streamed word would never get to turn.
        var shown = $"{timeline?.SessionId}|{working}|{string.Join('\n', todos.Select(todo => $"{todo.State} {todo.Text}"))}";
        if (shown == todosShown) return;
        todosShown = shown;
        todoBox.Visibility = todos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (todos.Count == 0)
        {
            todoBox.Child = null;
            return;
        }
        todoBox.BorderBrush = Theme.Brush("Line");
        var list = new StackPanel { Spacing = 8 };
        FrameworkElement? current = null;
        foreach (var todo in todos)
        {
            var row = TodoRow(todo, working);
            if (todo.State == TodoState.Running) current = row;
            list.Children.Add(row);
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // A long list opens at the step being worked on.
        if (current is not null) current.Loaded += (_, _) => current.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        todoBox.Child = scroll;
    }

    private static FrameworkElement TodoRow(TodoItem todo, bool working)
    {
        FrameworkElement mark = todo.State switch
        {
            TodoState.Running when working => new ProgressRing { IsActive = true, Width = 14, Height = 14, MinWidth = 14, MinHeight = 14, Foreground = Theme.Brush("Ink2") },
            TodoState.Running => TodoCircle("Ink2", dashed: false),
            TodoState.Done => new FontIcon { Glyph = "\uE930", FontSize = 15, Foreground = Theme.Brush("Ok") },
            TodoState.Skipped => new FontIcon { Glyph = "\uE738", FontSize = 13, Foreground = Theme.Brush("Faint") },
            _ => TodoCircle("Muted", dashed: true),
        };
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.Margin = new Thickness(0, 2, 0, 0);

        var words = new TextBlock
        {
            Text = todo.Text,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = Theme.Brush(todo.State switch { TodoState.Running => "Ink", TodoState.Skipped => "Faint", _ => "Muted" }),
        };
        if (todo.State == TodoState.Skipped) words.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(mark);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        AutomationProperties.SetAutomationId(row, $"WorkspaceTodo-{todo.State}");
        return row;
    }

    private static Microsoft.UI.Xaml.Shapes.Ellipse TodoCircle(string brush, bool dashed)
    {
        var circle = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 14, Height = 14, Stroke = Theme.Brush(brush), StrokeThickness = 1.4 };
        if (dashed) circle.StrokeDashArray = new DoubleCollection { 2, 1.6 };
        return circle;
    }
}
