using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The dock's Plan and Activity tabs: what the open Code session saved with <c>plan_write</c> and what its agent did with tools.
/// They follow the session on screen (<see cref="CodeChat"/> holds the data); with none open they say so.
/// </summary>
internal sealed partial class Workspace
{
    private readonly StackPanel planBody = new() { Spacing = 8, Padding = new Thickness(16, 12, 16, 16) };
    private readonly StackPanel planPicker = new() { Spacing = 1, Padding = new Thickness(8, 6, 8, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel activityRows = new() { Spacing = 1, Padding = new Thickness(8, 6, 8, 8) };
    private Button? approveButton, planFolderButton, planDeleteButton;
    private ToggleButton? failedOnly;
    private readonly StackPanel taskRows = new() { Spacing = 1, Padding = new Thickness(8, 6, 8, 8) };
    private Button? taskBack;

    private Border PlanPane()
    {
        approveButton = Ui.Button(Loc.T("workspace.plan_approve"), ApprovePlan, "pri", "WorkspacePlanApprove", Loc.T("workspace.plan_approve_tip"));
        planFolderButton = Ui.Button(Loc.T("workspace.plan_folder"), OpenPlanFolder, "ghost", "WorkspacePlanFolder", Loc.T("workspace.plan_folder_tip"));
        planDeleteButton = Ui.Button(Loc.T("common.delete"), () => _ = DeletePlan(), "ghost", "WorkspacePlanDelete");
        var actions = Ui.Row(4, approveButton, planFolderButton, planDeleteButton);
        var scroll = new ScrollViewer { Content = planBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(planPicker);
        body.Children.Add(scroll);
        var pane = Pane(TabLabel(DockTabs.Plan).ToUpperInvariant(), actions, body, "WorkspacePlanPane");
        PaintPlan();
        return pane;
    }

    private Border ActivityPane()
    {
        failedOnly = new ToggleButton { Content = Loc.T("workspace.activity_failed_only"), FontSize = 12, Padding = new Thickness(8, 3, 8, 3), MinHeight = 0 };
        AutomationProperties.SetAutomationId(failedOnly, "WorkspaceActivityFailed");
        failedOnly.Click += (_, _) => PaintActivity();
        var refresh = Ui.IconButton(Ui.GlyphRefresh, () => code?.RefreshActivity(), Loc.T("workspace.activity_refresh"), id: "WorkspaceActivityRefresh", size: 32);
        var scroll = new ScrollViewer { Content = activityRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var pane = Pane(TabLabel(DockTabs.Activity).ToUpperInvariant(), Ui.Row(4, failedOnly, refresh), scroll, "WorkspaceActivityPane");
        PaintActivity();
        return pane;
    }

    private Border TasksPane()
    {
        taskBack = Ui.Button("←", () => code?.CloseTask(), "ghost", "WorkspaceTaskBack", Loc.T("workspace.task_back"));
        var refresh = Ui.IconButton(Ui.GlyphRefresh, () => code?.RefreshTasks(), Loc.T("workspace.tasks_refresh"), id: "WorkspaceTasksRefresh", size: 32);
        var scroll = new ScrollViewer { Content = taskRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var pane = Pane(TabLabel(DockTabs.Tasks).ToUpperInvariant(), Ui.Row(4, taskBack, refresh), scroll, "WorkspaceTasksPane");
        PaintTasks();
        return pane;
    }

    private void PaintTasks()
    {
        taskRows.Children.Clear();
        if (taskBack is not null) taskBack.Visibility = code?.TaskPid is null ? Visibility.Collapsed : Visibility.Visible;
        if (OpenSessionView is null || code is null)
        {
            taskRows.Children.Add(Ui.Hint(Loc.T("workspace.tab_needs_session"), "Faint"));
            return;
        }
        if (code.TaskPid is { } pid && code.Tasks.FirstOrDefault(task => task.Pid == pid) is { } shown)
        {
            taskRows.Children.Add(TaskRow(shown, code.TaskPid is not null));
            var output = new TextBlock
            {
                Text = code.TaskOutput.Length == 0 ? Loc.T("workspace.task_no_output") : code.TaskOutput,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = Theme.Brush("Ink"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(8, 6, 8, 0),
            };
            AutomationProperties.SetAutomationId(output, "WorkspaceTaskOutput");
            taskRows.Children.Add(output);
            return;
        }
        if (code.Tasks.Count == 0)
        {
            taskRows.Children.Add(Ui.Hint(Loc.T("workspace.tasks_none"), "Faint"));
            return;
        }
        // Running ones first, then the newest.
        foreach (var task in code.Tasks.OrderByDescending(task => task.Running).ThenByDescending(task => task.StartedAt, StringComparer.Ordinal))
            taskRows.Children.Add(TaskRow(task, false));
    }

    private FrameworkElement TaskRow(CodeTaskView task, bool opened)
    {
        var state = task.Running ? Loc.T("workspace.task_running") : Loc.T("workspace.task_exited", ("code", task.ExitCode?.ToString() ?? "-"));
        var started = DateTimeOffset.TryParse(task.StartedAt, out var at) ? at.ToLocalTime().ToString("HH:mm:ss") : "";
        var head = Ui.Row(8,
            new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Theme.Brush(task.Running ? "Ok" : "Faint"), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = state, FontSize = 12, Foreground = Theme.Brush(task.Running ? "Ok" : "Muted"), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = Loc.T("workspace.task_started", ("time", started)), FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        var command = new TextBlock { Text = task.Command, FontFamily = new FontFamily("Consolas"), FontSize = 13, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var actions = Ui.Row(4);
        if (!opened) actions.Children.Add(Ui.Button(Loc.T("workspace.task_output"), () => code?.ReadTask(task.Pid), "ghost", $"WorkspaceTaskOpen-{task.Pid}"));
        if (task.Running) actions.Children.Add(Ui.Button(Loc.T("workspace.task_stop"), () => code?.StopTask(task.Pid), "ghost", $"WorkspaceTaskStop-{task.Pid}", Loc.T("workspace.task_stop_tip")));
        var stack = new StackPanel { Spacing = 3, Padding = new Thickness(8, 6, 8, 6) };
        stack.Children.Add(head);
        stack.Children.Add(command);
        stack.Children.Add(actions);
        AutomationProperties.SetAutomationId(stack, $"WorkspaceTask-{task.Pid}");
        AutomationProperties.SetName(stack, $"{task.Command} {state}");
        return stack;
    }

    /// <summary>The tabs repaint when the session on screen, its plans or its tool calls change.</summary>
    private void OnSideChanged()
    {
        // A plan the agent just saved is the thing to look at: the Plan tab comes forward.
        if (code is { NewPlan: true }) SelectTab(DockTabs.Plan);
        PaintPlan();
        PaintActivity();
        PaintTasks();
        PaintUsage();
        PaintUsagePane();
    }

    private void PaintPlan()
    {
        if (approveButton is null || planFolderButton is null || planDeleteButton is null) return;
        planBody.Children.Clear();
        planPicker.Children.Clear();
        planPicker.Visibility = Visibility.Collapsed;
        var open = OpenSessionView;
        var hasPlan = code?.PlanFile is not null;
        approveButton.Visibility = open is { Mode: ChatModes.Plan } && hasPlan ? Visibility.Visible : Visibility.Collapsed;
        planDeleteButton.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
        planFolderButton.Visibility = code is { PlanFolder.Length: > 0 } && Directory.Exists(code.PlanFolder) ? Visibility.Visible : Visibility.Collapsed;
        if (open is null || code is null)
        {
            planBody.Children.Add(Ui.Hint(Loc.T("workspace.tab_needs_session"), "Faint"));
            return;
        }
        if (code.Plans.Count == 0)
        {
            planBody.Children.Add(Ui.Hint(Loc.T("workspace.plan_none"), "Faint"));
            return;
        }
        // More than one plan: the person picks which to read (the newest is shown first).
        if (code.Plans.Count > 1)
        {
            planPicker.Visibility = Visibility.Visible;
            foreach (var plan in code.Plans)
                planPicker.Children.Add(Row($"WorkspacePlanFile-{plan.File}", plan.File == code.PlanFile, plan.Title.Length > 0 ? plan.Title : plan.File, ShortTime(plan.UpdatedAt), () => code.ReadPlan(plan.File)));
        }
        if (code.PlanText.Length == 0)
        {
            planBody.Children.Add(Ui.Hint(Loc.T("workspace.plan_loading"), "Faint"));
            return;
        }
        foreach (var block in MarkdownBlocks.Parse(code.PlanText)) planBody.Children.Add(PlanBlock(block));
    }

    /// <summary>A text block whose words carry the inline Markdown (bold, italic, code) of <paramref name="text"/>.</summary>
    private static TextBlock Formatted(string text, double size, string brush = "Ink", Windows.UI.Text.FontWeight? weight = null)
    {
        var block = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(brush), IsTextSelectionEnabled = true };
        if (weight is { } w) block.FontWeight = w;
        foreach (var span in MarkdownInline.Parse(text))
        {
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = span.Text };
            if (span.Bold) run.FontWeight = FontWeights.SemiBold;
            if (span.Italic) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            if (span.Code)
            {
                run.FontFamily = new FontFamily("Consolas");
                run.Foreground = Theme.Brush("Accent");
            }
            block.Inlines.Add(run);
        }
        return block;
    }

    /// <summary>A reply or a plan as the blocks of its Markdown, one under the other.</summary>
    private static FrameworkElement MarkdownView(string markdown, double size)
    {
        var stack = new StackPanel { Spacing = 6 };
        foreach (var block in MarkdownBlocks.Parse(markdown)) stack.Children.Add(PlanBlock(block, size));
        return stack;
    }

    private static FrameworkElement PlanBlock(MarkdownBlock block, double size = 13)
    {
        switch (block)
        {
            case MarkdownBlock.Heading heading:
            {
                var headSize = size + (heading.Level switch { 1 => 7.0, 2 => 3.5, 3 => 1.5, _ => 0.5 });
                var head = Formatted(heading.Text, headSize, weight: FontWeights.SemiBold);
                head.Margin = new Thickness(0, heading.Level <= 2 ? 8 : 4, 0, 0);
                return head;
            }
            case MarkdownBlock.Item item:
            {
                var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(item.Depth * 18, 0, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(item.Marker.Length > 2 ? 26 : 14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var text = Formatted(item.Text, size);
                Grid.SetColumn(text, 1);
                row.Children.Add(new TextBlock { Text = item.Marker, FontSize = size, Foreground = Theme.Brush("Muted") });
                row.Children.Add(text);
                return row;
            }
            case MarkdownBlock.Code code:
                return new Border
                {
                    Child = Ui.Mono(code.Text, 12),
                    Background = Theme.Brush("Bg"),
                    BorderBrush = Theme.Brush("Line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                };
            case MarkdownBlock.Rule:
                return new Border { Height = 1, Background = Theme.Brush("Line"), Margin = new Thickness(0, 6, 0, 6) };
            case MarkdownBlock.Paragraph paragraph:
                return Formatted(paragraph.Text, size);
            default:
                return new Border();
        }
    }

    /// <summary>Approving a plan lets the session act: it leaves plan mode (to Build, the mode a new session starts in).</summary>
    private void ApprovePlan()
    {
        if (OpenSessionView is { Mode: ChatModes.Plan } open) board?.SetMode(open.Id, ChatModes.Build);
    }

    private void OpenPlanFolder()
    {
        if (code is { PlanFolder.Length: > 0 } && Directory.Exists(code.PlanFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{code.PlanFolder}\"") { UseShellExecute = true });
    }

    private async Task DeletePlan()
    {
        if (code?.PlanFile is not { } file) return;
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.plan_delete_title"),
            Content = Loc.T("workspace.plan_delete_text", ("file", file)),
            PrimaryButtonText = Loc.T("common.delete"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await ask.ShowAsync() == ContentDialogResult.Primary) code.DeletePlan(file);
    }

    private static string ShortTime(string iso) =>
        DateTimeOffset.TryParse(iso, out var at) ? at.ToLocalTime().ToString("dd/MM HH:mm") : "";

    private void PaintActivity()
    {
        activityRows.Children.Clear();
        if (OpenSessionView is null || code is null)
        {
            activityRows.Children.Add(Ui.Hint(Loc.T("workspace.tab_needs_session"), "Faint"));
            return;
        }
        var failed = failedOnly?.IsChecked == true;
        // Tool calls and the other lines (questions, mode changes) in one list, newest first; "failed only" keeps the calls that failed.
        var lines = code.Activity.Where(item => !failed || !item.Ok).Select(item => (At: item.At, Row: (Func<FrameworkElement>)(() => ActivityRow(item))))
            .Concat(failed ? [] : code.Events.Select(item => (At: item.At, Row: (Func<FrameworkElement>)(() => EventRow(item)))))
            .OrderByDescending(line => line.At, StringComparer.Ordinal)
            .ToList();
        if (lines.Count == 0)
        {
            activityRows.Children.Add(Ui.Hint(Loc.T(code.Activity.Count == 0 && code.Events.Count == 0 ? "workspace.activity_none" : "workspace.activity_no_failed"), "Faint"));
            return;
        }
        foreach (var line in lines) activityRows.Children.Add(line.Row());
    }

    /// <summary>A question the agent asked and how it was answered, or a change of mode.</summary>
    private static FrameworkElement EventRow(CodeEventView item)
    {
        var at = DateTimeOffset.TryParse(item.At, out var time) ? time.ToLocalTime().ToString("HH:mm:ss") : "";
        var isMode = item.Kind == "mode";
        var answer = item.Detail switch
        {
            "asked" => Loc.T("workspace.event_asked"),
            "allowed-user" => Loc.T("workspace.event_allowed_user"),
            "allowed-mode" => Loc.T("workspace.event_allowed_mode"),
            "denied" => Loc.T("workspace.event_denied"),
            "timeout" => Loc.T("workspace.event_timeout"),
            _ => Loc.T("workspace.event_failed"),
        };
        var bad = !isMode && item.Detail is "denied" or "timeout" or "error" or "failed";
        var head = Ui.Row(8,
            new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Brush(isMode ? "Accent" : bad ? "Bad" : "Warn"), VerticalAlignment = VerticalAlignment.Center },
            Ui.Pill(Loc.T(isMode ? "workspace.event_mode" : "workspace.event_question"), "Muted"),
            new TextBlock { Text = isMode ? item.Summary : answer, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(bad ? "Bad" : "Ink"), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = at, FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel { Spacing = 2, Padding = new Thickness(8, 5, 8, 5) };
        stack.Children.Add(head);
        if (!isMode && item.Summary.Length > 0)
            stack.Children.Add(new TextBlock { Text = item.Summary, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 0, 0), IsTextSelectionEnabled = true });
        AutomationProperties.SetAutomationId(stack, $"WorkspaceActivity-{item.Kind}");
        AutomationProperties.SetName(stack, $"{item.Kind} {item.Summary} {item.Detail}");
        return stack;
    }

    private static FrameworkElement ActivityRow(CodeActivityView item)
    {
        var at = DateTimeOffset.TryParse(item.At, out var time) ? time.ToLocalTime().ToString("HH:mm:ss") : "";
        var risk = item.Risk.Length > 0 && item.Risk != "read" ? Ui.Pill(item.Risk, item.Risk is "exec" or "destructive" ? "Warn" : "Muted") : new Border();
        var head = Ui.Row(8,
            new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Brush(item.Ok ? "Ok" : "Bad"), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = item.Tool, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(item.Ok ? "Ink" : "Bad"), VerticalAlignment = VerticalAlignment.Center },
            risk,
            new TextBlock { Text = Loc.T("workspace.activity_time", ("time", at), ("ms", item.DurationMs)), FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel { Spacing = 2, Padding = new Thickness(8, 5, 8, 5) };
        stack.Children.Add(head);
        if (!string.IsNullOrEmpty(item.Input))
            stack.Children.Add(new TextBlock { Text = item.Input, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 0, 0), IsTextSelectionEnabled = true });
        if (!string.IsNullOrEmpty(item.Error))
            stack.Children.Add(new TextBlock { Text = item.Error, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 0, 0), IsTextSelectionEnabled = true });
        AutomationProperties.SetAutomationId(stack, $"WorkspaceActivity-{item.Tool}");
        AutomationProperties.SetName(stack, $"{item.Tool} {(item.Ok ? "ok" : "failed")}");
        return stack;
    }
}
