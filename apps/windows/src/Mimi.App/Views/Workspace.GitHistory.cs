using System.Collections.ObjectModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Mimi.App.Views;

/// <summary>
/// The dock's Git history tab: the tree of branches and commits of the folder, newest first. It only looks
/// (<see cref="GitHistory"/>): a commit opens to its message and files, a file to its diff. Only the rows on screen
/// are made, so a long history costs a screenful.
/// </summary>
internal sealed partial class Workspace
{
    private const double HistoryRowHeight = 50;
    /// <summary>The graph never takes more of a narrow dock than this; lanes move closer instead.</summary>
    private const double HistoryGraphWidth = 112;
    private const int HistoryFileRows = 300;
    private static readonly string[] LaneColors = ["Accent", "Ok", "Warn", "Violet", "Info", "Bad"];

    /// <summary>One row of the list: the files not committed yet, a commit, or what is under the oldest one.</summary>
    private abstract record HistoryRow(string Key);
    private sealed record UncommittedRow(int Count) : HistoryRow($"uncommitted {Count}");
    private sealed record CommitRow(GitCommit Commit, GraphRow Graph, bool Here, string Ago, double Lane, double GraphWidth) : HistoryRow(
        $"{Commit.Hash} {Here} {Ago} {Lane} {GraphWidth} {string.Join(' ', Graph.Above)} {string.Join(' ', Graph.Below)} {string.Join(' ', Commit.Refs.Select(name => $"{name.Kind}:{name.Name}"))}");
    private sealed record OlderRow(bool More, bool Shallow) : HistoryRow($"older {More} {Shallow}");

    /// <summary>
    /// The list asks for the rows on screen only and hands back the ones that left it: their holders are used
    /// again, so scrolling through thousands of commits does not keep thousands of rows.
    /// </summary>
    private sealed class HistoryRowFactory(Func<object, UIElement> make) : IElementFactory
    {
        private readonly Stack<Border> free = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var holder = free.TryPop(out var used) ? used : new Border();
            holder.Child = make(args.Data);
            return holder;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is not Border holder) return;
            holder.Child = null;
            free.Push(holder);
        }
    }

    private readonly ObservableCollection<HistoryRow> historyRows = [];
    private readonly ItemsRepeater historyList = new() { Layout = new StackLayout { Spacing = 0 } };
    private readonly ScrollViewer historyScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ScrollViewer historyDetail = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBlock historyStatus = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 12, 14, 12), Visibility = Visibility.Collapsed };
    private readonly TextBlock historyBranch = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock historyScope = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private string historyFolder = "";
    private bool historyAll = true;
    private int historyCount = GitHistory.PageSize;
    private bool historyMore, historyLoading, historyBusy;
    /// <summary>Only the newest read may draw.</summary>
    private int historyRead, historyOpened;

    private Border HistoryPane()
    {
        historyList.ItemTemplate = new HistoryRowFactory(item => item switch
        {
            UncommittedRow row => UncommittedLine(row),
            CommitRow row => CommitLine(row),
            OlderRow row => OlderLine(row),
            _ => new TextBlock(),
        });
        historyList.ItemsSource = historyRows;
        historyScroll.Content = historyList;
        AutomationProperties.SetAutomationId(historyScroll, "WorkspaceHistoryList");
        AutomationProperties.SetAutomationId(historyStatus, "WorkspaceHistoryStatus");
        AutomationProperties.SetAutomationId(historyBranch, "WorkspaceHistoryBranch");
        historyStatus.Foreground = Theme.Brush("Muted");
        historyStatus.FontFamily = ReadingFont;
        historyBranch.Foreground = Theme.Brush("Muted");
        historyBranch.FontFamily = ReadingFont;
        historyScope.Foreground = Theme.Brush("Ink2");
        // The next page is asked for a few screens before the end.
        historyScroll.ViewChanged += (_, _) =>
        {
            if (historyMore && historyScroll.VerticalOffset > historyScroll.ScrollableHeight - 600) LoadOlder();
        };

        var scope = Picker(historyScope, "WorkspaceHistoryScope", Loc.T("githistory.scope"));
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Items.Add(MenuEntry(Loc.T("githistory.all_branches"), "WorkspaceHistoryScope-all", () => ChooseHistoryScope(all: true)));
        menu.Items.Add(MenuEntry(Loc.T("githistory.this_branch"), "WorkspaceHistoryScope-current", () => ChooseHistoryScope(all: false)));
        scope.Flyout = menu;
        historyScope.Text = Loc.T("githistory.all_branches");

        var head = new Grid { Padding = new Thickness(14, 4, 6, 4), ColumnSpacing = 8, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(scope, 1);
        head.Children.Add(historyBranch);
        head.Children.Add(scope);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var list = new Grid();
        list.Children.Add(historyScroll);
        list.Children.Add(historyStatus);
        Grid.SetRow(list, 1);
        Grid.SetRow(historyDetail, 1);
        body.Children.Add(head);
        body.Children.Add(list);
        body.Children.Add(historyDetail);
        // The detail takes the list's place: a narrow dock has no room for both side by side.
        historyDetail.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            list.Visibility = historyDetail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);

        if (code is not null)
        {
            code.Changed += OnHistoryTurn;
            Closed += (_, _) => code.Changed -= OnHistoryTurn;
        }
        var refresh = Ui.Button(Loc.T("githistory.refresh"), () => _ = RefreshHistory(), "ghost", "WorkspaceHistoryRefresh");
        return Pane(TabLabel(DockTabs.History).ToUpperInvariant(), refresh, body, "WorkspaceHistoryPane");
    }

    private bool HistoryOnScreen => layout.DockTab == DockTabs.History && rightZoneShown;

    /// <summary>A turn that just ended may have committed: the tab on screen reads again (a hidden one does when it comes forward).</summary>
    private void OnHistoryTurn()
    {
        var busy = code?.Timeline?.Busy == true;
        if (historyBusy && !busy && HistoryOnScreen) _ = RefreshHistory();
        historyBusy = busy;
    }

    private void ChooseHistoryScope(bool all)
    {
        historyAll = all;
        historyScope.Text = Loc.T(all ? "githistory.all_branches" : "githistory.this_branch");
        historyCount = GitHistory.PageSize;
        historyScroll.ChangeView(null, 0, null, disableAnimation: true);
        CloseCommit();
        _ = RefreshHistory();
    }

    private void LoadOlder()
    {
        if (historyLoading || !historyMore) return;
        historyCount += GitHistory.PageSize;
        _ = RefreshHistory();
    }

    private async Task RefreshHistory()
    {
        var folder = root;
        if (folder != historyFolder)
        {
            // Another folder: nothing of the old one stays on screen while git reads.
            historyFolder = folder;
            historyCount = GitHistory.PageSize;
            historyRows.Clear();
            historyBranch.Text = "";
            CloseCommit();
        }
        var read = ++historyRead;
        historyLoading = true;
        if (historyRows.Count == 0) ShowHistoryStatus(Loc.T("githistory.loading"));
        var (all, count) = (historyAll, historyCount);
        try
        {
            var (page, graph) = await Task.Run(async () =>
            {
                var found = await GitHistory.Load(Programs.Resolve("git"), folder, all, count);
                return (found, GitGraph.Layout(found.Commits));
            });
            if (read != historyRead || folder != root) return;
            ShowHistory(page, graph);
        }
        catch (Exception error)
        {
            // Nobody waits for this method: an error that got out would end the app.
            if (read == historyRead) ShowHistoryStatus(Loc.T("githistory.failed", ("message", error.Message)));
        }
        finally
        {
            if (read == historyRead) historyLoading = false;
        }
    }

    private void ShowHistoryStatus(string words)
    {
        historyStatus.Text = words;
        historyStatus.Visibility = Visibility.Visible;
    }

    private void ShowHistory(GitHistoryPage page, IReadOnlyList<GraphRow> graph)
    {
        historyMore = page.HasMore;
        historyBranch.Text = page.State is GitHistoryState.Ok or GitHistoryState.NoCommits
            ? page.Branch.Length > 0 ? Loc.T("githistory.on_branch", ("name", page.Branch)) : page.Head.Length > 0 ? Loc.T("githistory.detached") : ""
            : "";
        ToolTipService.SetToolTip(historyBranch, historyBranch.Text.Length > 0 ? historyBranch.Text : null);
        var rows = new List<HistoryRow>();
        if (page.Uncommitted > 0) rows.Add(new UncommittedRow(page.Uncommitted));
        var lanes = graph.Count == 0 ? 1 : graph.Max(row => row.Width);
        var spacing = Math.Min(14, (HistoryGraphWidth - 8) / lanes);
        var width = 8 + lanes * spacing;
        var now = DateTimeOffset.Now;
        for (var i = 0; i < page.Commits.Count; i++)
        {
            var commit = page.Commits[i];
            rows.Add(new CommitRow(commit, graph[i], commit.Hash == page.Head, GitHistory.Ago(commit.When, now), spacing, width));
        }
        if (page.State == GitHistoryState.Ok && (page.HasMore || page.Shallow)) rows.Add(new OlderRow(page.HasMore, page.Shallow));
        SetHistoryRows(rows);

        var words = page.State switch
        {
            GitHistoryState.NoGit => Loc.T("githistory.no_git"),
            GitHistoryState.NotRepository => Loc.T("githistory.not_repo"),
            GitHistoryState.NoCommits => Loc.T("githistory.no_commits"),
            GitHistoryState.Failed => Loc.T("githistory.failed", ("message", page.Error)),
            _ => "",
        };
        // Under the "not committed" row when there is one, or the words would lie on it.
        historyStatus.Margin = new Thickness(14, rows.Count > 0 ? HistoryRowHeight + 12 : 12, 14, 12);
        historyStatus.VerticalAlignment = VerticalAlignment.Top;
        if (words.Length == 0) historyStatus.Visibility = Visibility.Collapsed;
        else ShowHistoryStatus(words);
    }

    /// <summary>Keeps the rows that did not change, so the list does not jump when it is read again.</summary>
    private void SetHistoryRows(List<HistoryRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == historyRows.Count) historyRows.Add(rows[i]);
            else if (historyRows[i].Key != rows[i].Key) historyRows[i] = rows[i];
        }
        while (historyRows.Count > rows.Count) historyRows.RemoveAt(historyRows.Count - 1);
    }

    // ---------- the rows ----------

    private static Button HistoryButton(UIElement content, string id, string name, Action act)
    {
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            MinWidth = 0,
            CornerRadius = new CornerRadius(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    private UIElement UncommittedLine(UncommittedRow row)
    {
        var title = Loc.T("githistory.uncommitted", ("count", row.Count));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        words.Children.Add(new TextBlock { Text = title, FontFamily = ReadingFont, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Warn"), TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock { Text = Loc.T("githistory.uncommitted_open"), FontFamily = ReadingFont, FontSize = 12, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis });
        var grid = new Grid { Height = HistoryRowHeight, ColumnSpacing = 6, Padding = new Thickness(8, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Ellipse { Width = 10, Height = 10, Stroke = Theme.Brush("Warn"), StrokeThickness = 2, StrokeDashArray = [1.5, 1], VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return HistoryButton(grid, "WorkspaceHistoryUncommitted", title, () =>
        {
            ShowChangesOf(turn: false);
            SelectTab(DockTabs.Changes);
        });
    }

    private UIElement CommitLine(CommitRow row)
    {
        var commit = row.Commit;
        var subject = new TextBlock { Text = commit.Subject, FontFamily = ReadingFont, FontSize = 13, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (row.Here) subject.FontWeight = FontWeights.SemiBold;

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (row.Here) meta.Children.Add(Chip(Loc.T("githistory.here"), "Accent", filled: true));
        // As many names as a narrow dock holds beside the author; the rest are in the row's tip and the commit's page.
        var shown = row.Here ? 1 : 2;
        foreach (var name in commit.Refs.Take(shown)) meta.Children.Add(RefChip(name));
        if (commit.Refs.Count > shown) meta.Children.Add(Chip($"+{commit.Refs.Count - shown}", "Muted"));
        var who = new TextBlock { Text = $"{commit.Author} · {row.Ago}", FontFamily = ReadingFont, FontSize = 12, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var second = new Grid { ColumnSpacing = 4 };
        second.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        second.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        second.Children.Add(meta);
        Grid.SetColumn(who, 1);
        second.Children.Add(who);

        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        words.Children.Add(subject);
        words.Children.Add(second);

        var grid = new Grid { Height = HistoryRowHeight, ColumnSpacing = 6, Padding = new Thickness(8, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(row.GraphWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(GraphCell(row));
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);

        var names = commit.Refs.Count > 0 ? string.Join(", ", commit.Refs.Select(name => name.Name)) + "\n" : "";
        ToolTipService.SetToolTip(grid, $"{names}{commit.Subject}\n{commit.Short} · {commit.Author} · {FullTime(commit.When)}");
        var button = HistoryButton(grid, $"WorkspaceHistoryCommit-{commit.Short}", $"{commit.Subject} · {commit.Author}", () => _ = OpenCommit(row.Commit));
        return button;
    }

    private static Canvas GraphCell(CommitRow row)
    {
        var canvas = new Canvas { Width = row.GraphWidth, Height = HistoryRowHeight, FlowDirection = FlowDirection.LeftToRight };
        double X(int lane) => 4 + (lane + 0.5) * row.Lane;
        const double middle = HistoryRowHeight / 2;
        void Draw(GraphLine line, double top, double bottom)
        {
            Shape shape;
            if (line.From == line.To)
            {
                shape = new Line { X1 = X(line.From), Y1 = top, X2 = X(line.To), Y2 = bottom };
            }
            else
            {
                var half = (top + bottom) / 2;
                var figure = new PathFigure { StartPoint = new Point(X(line.From), top) };
                figure.Segments.Add(new BezierSegment { Point1 = new Point(X(line.From), half), Point2 = new Point(X(line.To), half), Point3 = new Point(X(line.To), bottom) });
                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                shape = new Path { Data = geometry };
            }
            shape.Stroke = Theme.Brush(LaneColors[line.Color % LaneColors.Length]);
            shape.StrokeThickness = 1.6;
            canvas.Children.Add(shape);
        }
        foreach (var line in row.Graph.Above) Draw(line, 0, middle);
        foreach (var line in row.Graph.Below) Draw(line, middle, HistoryRowHeight);

        var color = Theme.Brush(LaneColors[row.Graph.Color % LaneColors.Length]);
        void Dot(double size, Brush fill, Brush stroke, double thickness)
        {
            var dot = new Ellipse { Width = size, Height = size, Fill = fill, Stroke = stroke, StrokeThickness = thickness };
            Canvas.SetLeft(dot, X(row.Graph.Lane) - size / 2);
            Canvas.SetTop(dot, middle - size / 2);
            canvas.Children.Add(dot);
        }
        // Where the folder stands: a ring around the dot. A merge: a hollow dot.
        if (row.Here) Dot(15, Theme.Brush("Panel"), Theme.Brush("Ink"), 2);
        if (row.Commit.Parents.Count > 1) Dot(9, Theme.Brush("Panel"), color, 2);
        else Dot(8, color, color, 1);
        return canvas;
    }

    private static Border Chip(string text, string brush, bool filled = false) => new()
    {
        Child = new TextBlock
        {
            Text = text,
            FontFamily = ReadingFont,
            FontSize = 11,
            Foreground = filled ? new SolidColorBrush(Microsoft.UI.Colors.White) : Theme.Brush(brush),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 110,
        },
        Background = filled ? Theme.Brush(brush) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        BorderBrush = Theme.Brush(brush),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(5, 0, 5, 1),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A branch, a branch of another computer (dimmer) or a tag (with its mark).</summary>
    private static Border RefChip(GitRef name) => name.Kind switch
    {
        GitRefKind.Tag => Chip($"🏷 {name.Name}", "Warn"),
        GitRefKind.Remote => Chip(name.Name, "Muted"),
        _ => Chip(name.Name, "Ok"),
    };

    private UIElement OlderLine(OlderRow row)
    {
        var stack = new StackPanel { Padding = new Thickness(14, 8, 14, 12), Spacing = 6 };
        if (row.More) stack.Children.Add(Ui.Button(Loc.T("githistory.more"), LoadOlder, "ghost", "WorkspaceHistoryMore"));
        else if (row.Shallow) stack.Children.Add(Ui.Hint(Loc.T("githistory.shallow"), "Faint"));
        return stack;
    }

    private static string FullTime(DateTimeOffset when) => when.ToLocalTime().ToString("d MMM yyyy HH:mm", Loc.Culture);

    // ---------- one commit ----------

    private void CloseCommit()
    {
        historyOpened++;
        historyDetail.Visibility = Visibility.Collapsed;
        historyDetail.Content = null;
    }

    private async Task OpenCommit(GitCommit commit)
    {
        var folder = historyFolder;
        var opened = ++historyOpened;
        var back = Ui.Button(Loc.T("githistory.back"), CloseCommit, "ghost", "WorkspaceHistoryBack");
        var stack = new StackPanel { Spacing = 8, Padding = new Thickness(14, 8, 14, 16) };
        stack.Children.Add(back);
        var message = new TextBlock { Text = commit.Subject, FontFamily = ReadingFont, FontSize = 14, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(message, "WorkspaceHistoryMessage");
        stack.Children.Add(message);
        stack.Children.Add(new TextBlock { Text = $"{commit.Author} · {FullTime(commit.When)}", FontFamily = ReadingFont, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var id = Ui.Row(8, new TextBlock { Text = commit.Short, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center },
            Ui.Button(Loc.T("githistory.copy_hash"), () => CopyText(commit.Hash), "ghost", "WorkspaceHistoryCopy"));
        stack.Children.Add(id);
        // All of the commit's names, one to a line: a long branch name is read whole here.
        foreach (var name in commit.Refs)
        {
            var chip = RefChip(name);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            ((TextBlock)chip.Child).MaxWidth = double.PositiveInfinity;
            ((TextBlock)chip.Child).TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(chip);
        }
        if (commit.Parents.Count > 1) stack.Children.Add(Ui.Hint(Loc.T("githistory.merge_note"), "Faint"));
        historyDetail.Content = stack;
        historyDetail.ChangeView(null, 0, null, disableAnimation: true);
        historyDetail.Visibility = Visibility.Visible;
        back.Loaded += (_, _) => back.Focus(FocusState.Programmatic);
        try
        {
            var git = Programs.Resolve("git");
            if (git is null) return;
            var detail = await Task.Run(() => GitHistory.Detail(git, folder, commit));
            if (opened != historyOpened) return;
            if (detail.Message.Length > 0) message.Text = detail.Message;
            if (!detail.Ok)
            {
                stack.Children.Add(Ui.Hint(Loc.T("githistory.failed", ("message", detail.Error)), "Bad"));
                return;
            }
            stack.Children.Add(Ui.Hint(detail.Files.Count == 0 ? Loc.T("githistory.no_files") : Loc.T("githistory.files", ("count", detail.Files.Count)), "Muted"));
            var files = new StackPanel { Margin = new Thickness(-6, 0, -6, 0) };
            foreach (var file in detail.Files.Take(HistoryFileRows)) files.Children.Add(FileOfCommit(folder, commit, file));
            stack.Children.Add(files);
            if (detail.Files.Count > HistoryFileRows) stack.Children.Add(Ui.Hint(Loc.T("githistory.more_files", ("count", detail.Files.Count - HistoryFileRows)), "Faint"));
        }
        catch (Exception error)
        {
            if (opened == historyOpened) stack.Children.Add(Ui.Hint(Loc.T("githistory.failed", ("message", error.Message)), "Bad"));
        }
    }

    /// <summary>A file of a commit: its letter, name and line counts; a press shows or hides its diff under it.</summary>
    private FrameworkElement FileOfCommit(string folder, GitCommit commit, GitFileChange file)
    {
        var slash = file.Path.LastIndexOf('/');
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = file.Path[(slash + 1)..], FontFamily = ReadingFont, FontSize = 13, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis });
        var from = file.OldPath is { } old ? $"{old} → " : "";
        var under = from.Length > 0 ? from + file.Path : slash > 0 ? file.Path[..slash] : "";
        if (under.Length > 0) names.Children.Add(new TextBlock { Text = under, FontFamily = ReadingFont, FontSize = 11, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis });

        var sums = Ui.Row(6);
        sums.VerticalAlignment = VerticalAlignment.Center;
        TextBlock Count(string text, string brush) => new() { Text = text, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Theme.Brush(brush) };
        if (file.Added is null) sums.Children.Add(new TextBlock { Text = Loc.T("githistory.binary"), FontFamily = ReadingFont, FontSize = 11, Foreground = Theme.Brush("Faint") });
        else
        {
            sums.Children.Add(Count($"+{file.Added}", "Ok"));
            sums.Children.Add(Count($"-{file.Removed}", "Bad"));
        }

        var letter = file.Status.ToString();
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 5, 6, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = letter, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = StateBrush(letter), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(names, 1);
        Grid.SetColumn(sums, 2);
        grid.Children.Add(names);
        grid.Children.Add(sums);
        ToolTipService.SetToolTip(grid, from + file.Path);

        var holder = new StackPanel();
        TextBox? diff = null;
        var row = HistoryButton(grid, $"WorkspaceHistoryFile-{file.Path}", $"{letter} {file.Path}", () => _ = Toggle());
        holder.Children.Add(row);
        return holder;

        async Task Toggle()
        {
            if (diff is not null)
            {
                diff.Visibility = diff.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                return;
            }
            var box = diff = new TextBox
            {
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FlowDirection = FlowDirection.LeftToRight,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Leelawadee UI"), FontSize = 11, MaxHeight = 320, IsSpellCheckEnabled = false,
                Margin = new Thickness(6, 0, 6, 6),
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            AutomationProperties.SetAutomationId(box, "WorkspaceHistoryDiff");
            AutomationProperties.SetName(box, file.Path);
            holder.Children.Add(box);
            try
            {
                var git = Programs.Resolve("git");
                if (git is null) return;
                if (file.Added is null) box.Text = Loc.T("githistory.binary");
                else
                {
                    var text = await Task.Run(() => GitHistory.Diff(git, folder, commit, file));
                    box.Text = text.Length > 0 ? text : Loc.T("githistory.no_diff");
                }
            }
            catch (Exception error)
            {
                box.Text = error.Message;
            }
        }
    }
}
