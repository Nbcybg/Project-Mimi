using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.App.Views;

/// <summary>
/// The Code sessions of the Workspace window: the list on the left, and in the middle the open session as a terminal-like
/// conversation (what was asked, the commands the agent ran with their output, what it said, and its permission questions).
/// The window keeps no copy of any of it: <see cref="CodeSessionBoard"/> and <see cref="CodeChat"/> hold the state.
/// </summary>
internal sealed partial class Workspace
{
    private readonly CodeSessionBoard? board;
    private readonly CodeChat? code;
    private readonly StackPanel sessionRows = new() { Spacing = 1 };
    private readonly TextBox sessionSearch = new() { FontSize = 13, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly StackPanel timelineStack = new() { Spacing = 10, Padding = new Thickness(18, 14, 18, 14), MaxWidth = 900 };
    private readonly ScrollViewer timelineScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
    /// <summary>The subway line beside the chat: one dot per thing said, each a jump to it.</summary>
    private readonly Canvas stationRail = new() { Width = 26 };
    private readonly List<Button> railDots = [];
    private readonly List<TextBlock> railTips = [];
    private readonly List<double> railTops = [];
    private IReadOnlyList<ChatStation> railStations = [];
    private IReadOnlyList<ChatBranch> railBranches = [];
    private IReadOnlyList<int> railDrawn = [];
    private string railKey = "";
    private int? railPinnedLine;
    private double? railTarget;
    private bool railArrived;
    private bool measurePending;
    private readonly TextBlock chatTitle = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock codeProblem = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 6, 14, 0), Visibility = Visibility.Collapsed };
    private TextBlock timelineHint = new();
    private Button? sendButton;
    private Button? stopButton;
    private CodeSessionFilter sessionFilter = new();
    private DispatcherQueueTimer? repaint;
    private string? firstMessage;
    private bool stickToBottom = true;
    private long shownId;
    private long? keptUnread;

    // ---------- wiring ----------

    private void ConnectSessions()
    {
        if (board is null || code is null) return;
        board.Changed += OnBoardChanged;
        board.Created += OnCreated;
        board.Failed += OnFailed;
        code.Changed += OnCodeChanged;
        code.SideChanged += OnSideChanged;
        Closed += (_, _) =>
        {
            board.Changed -= OnBoardChanged;
            board.Created -= OnCreated;
            board.Failed -= OnFailed;
            code.Changed -= OnCodeChanged;
            code.SideChanged -= OnSideChanged;
            repaint?.Stop();
        };
        // The window may open long after the list was asked for.
        if (!board.Loaded) board.Refresh();
        FillSessions();
        PaintJobs();
        PaintChat();
        PaintPlan();
        PaintActivity();
        PaintTasks();
        // The session that was open when this window was closed comes back as it was.
        if (code.OpenId is { } open && board.Get(open) is { } again) ShowFolderOf(again);
    }

    private void OnBoardChanged()
    {
        // What arrives while a session is open on screen has been read, unless the person has just marked it unread.
        if (code?.OpenId is { } open && open != keptUnread && board?.Get(open) is { Unread: true }) board.MarkRead(open);
        FillSessions();
        PaintJobs();
        UpdateHome();
        PaintHeader();
        if (wanted is { } asked && board?.Get(asked) is { } found)
        {
            wanted = null;
            OpenSession(found);
        }
        // The mode may have changed (the plan's Approve button follows it).
        PaintPlan();
    }

    private readonly StackPanel jobStrip = new() { Spacing = 6, Margin = new Thickness(14, 6, 14, 0) };

    private static string JobState(CodeJobView job) => job.State switch
    {
        "waiting" => Loc.T("workspace.job_waiting"),
        "running" => job.Phase switch
        {
            "check" => Loc.T("workspace.job_checking"),
            "review" => Loc.T("workspace.job_reviewing"),
            _ => Loc.T("workspace.job_coding"),
        },
        _ => $"{Loc.T("workspace.job_paused")}: {JobReason(job.Reason)}",
    };

    private static string JobReason(string reason) => reason switch
    {
        "budget" => Loc.T("workspace.job_reason_budget"),
        "three-failures" => Loc.T("workspace.job_reason_failures"),
        "same-error" => Loc.T("workspace.job_reason_same_error"),
        "pc-offline" => Loc.T("workspace.job_reason_offline"),
        "restart" => Loc.T("workspace.job_reason_restart"),
        "permission-gone" or "expired" => Loc.T("workspace.job_reason_permission"),
        "denied" or "no-answer" => Loc.T("workspace.job_reason_denied"),
        _ => Loc.T("workspace.job_reason_other"),
    };

    /// <summary>The unattended jobs that are not over, each with its stop button.</summary>
    private void PaintJobs()
    {
        jobStrip.Children.Clear();
        var open = board?.Jobs.Where(job => job.IsOpen).ToList() ?? [];
        jobStrip.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var job in open)
        {
            var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = Loc.T("workspace.job_title", ("title", job.Title)), FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var used = Loc.T("workspace.job_used", ("round", job.Round), ("tokens", job.Tokens.ToString("N0")), ("max", job.MaxTokens.ToString("N0")));
            var money = job.CostUsd > 0 ? $" · ${job.CostUsd:0.00}" : "";
            words.Children.Add(new TextBlock { Text = $"{JobState(job)} · {used}{money}", FontSize = 12, Foreground = Theme.Brush(job.State == "paused" ? "Warn" : "Muted"), TextWrapping = TextWrapping.Wrap });
            ToolTipService.SetToolTip(words, job.Folder);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(Ui.Button(Loc.T("workspace.job_open"), () => OpenCode(job.CodeId), "ghost", "WorkspaceJobOpen"));
            if (job.State == "paused")
            {
                var (more, _) = job.More;
                var label = more > 0 ? Loc.T("workspace.job_resume_more", ("tokens", more.ToString("N0"))) : Loc.T("workspace.job_resume");
                buttons.Children.Add(Ui.Button(label, () => board?.ResumeJob(job), id: "WorkspaceJobResume"));
            }
            buttons.Children.Add(Ui.Button(Loc.T("workspace.job_stop"), () => board?.StopJob(job.Id), id: "WorkspaceJobStop"));

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(words);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            var box = new Border { Child = row, Padding = new Thickness(12, 6, 8, 6), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Theme.Brush("Line") };
            AutomationProperties.SetAutomationId(box, "WorkspaceJob");
            jobStrip.Children.Add(box);
        }
    }

    private void OnCodeChanged()
    {
        // A stream of small frames repaints at most a few times a second.
        repaint ??= DispatcherQueue.CreateTimer();
        repaint.Interval = TimeSpan.FromMilliseconds(70);
        repaint.IsRepeating = false;
        repaint.Tick -= RepaintTick;
        repaint.Tick += RepaintTick;
        if (!repaint.IsRunning) repaint.Start();
    }

    private void RepaintTick(DispatcherQueueTimer sender, object args)
    {
        // Stopped by hand, as in App.PostAfter: with IsRepeating off this timer still went on ticking, and an idle
        // session was drawn 13 times a second for as long as it stayed open.
        sender.Stop();
        PaintChat();
    }

    private void OnCreated(CodeSessionView made)
    {
        // A session made under a folded one must not be born hidden.
        if (made.ParentId is { } above && layout.CollapsedGroups.Remove(CodeSessionRows.NodeKey(above)))
        {
            save();
            FillSessions();
        }
        // A session made under another (the row menu) opens at once; one made by sending first words opens with them.
        if (openCreated)
        {
            openCreated = false;
            forkText = null;
            OpenSession(made);
            return;
        }
        // Only the session this window asked for (by sending its first words) is opened here.
        if (firstMessage is not { } text || code is null) return;
        firstMessage = null;
        OpenSession(made, text);
    }

    private void OnFailed(string message)
    {
        // A refused first message goes back to the box: nothing was lost.
        if (firstMessage is { } text && composer.Text.Length == 0) composer.Text = text;
        firstMessage = null;
        if (forkText is { } forked && composer.Text.Length == 0) composer.Text = forked;
        forkText = null;
        openCreated = false;
        codeProblem.Text = message;
        codeProblem.Visibility = Visibility.Visible;
    }

    private long? wanted;

    /// <summary>Opens a session asked for from outside this window (a report in a chat), once the list has it.</summary>
    internal void OpenCode(long id)
    {
        if (board is null) return;
        if (board.Get(id) is { } session)
        {
            wanted = null;
            OpenSession(session);
            return;
        }
        wanted = id;
        board.Refresh();
    }

    private void OpenSession(CodeSessionView session, string? first = null) => _ = OpenSessionAsync(session, first);

    private async Task OpenSessionAsync(CodeSessionView session, string? first)
    {
        if (code is null) return;
        codeProblem.Visibility = Visibility.Collapsed;
        // A session of another folder moves the files, changes and terminal: the person says yes first.
        if (FolderDiffers(session) && await AskSwitchFolder(session)) SwitchRoot(session.Folder);
        stickToBottom = true;
        keptUnread = null;
        code.Open(session.Id);
        if (first is not null) code.Send(first);
        FillSessions();
    }

    /// <summary>The files, changes and terminal follow the session's folder, when this computer has it.</summary>
    private void ShowFolderOf(CodeSessionView session)
    {
        if (!string.Equals(session.Folder.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) && Directory.Exists(session.Folder)) SwitchRoot(session.Folder);
    }

    /// <summary>The open session as the board last had it (the board hears the core's list first, so this is never behind the timeline's copy).</summary>
    private CodeSessionView? OpenSessionView => code?.OpenId is { } id ? board?.Get(id) ?? code.Timeline?.Session : null;

    // ---------- the list (left): Workspace.SessionRail.cs ----------

    /// <summary>"+": the box is for a new session now. It is made in the project folder, with the remembered mode, model and effort, when the first words are sent.</summary>
    private void NewSession() => _ = NewSessionAsync();

    private async Task NewSessionAsync()
    {
        if (board is null || code is null) return;
        // It goes on where the open session was: its model, effort and mode, and its folder.
        var from = OpenSessionView;
        if (from is not null) Remember(from);
        composingNew = true;
        code.Close();
        PaintChat();
        if (from is not null && FolderDiffers(from) && await AskSwitchFolder(from)) SwitchRoot(from.Folder);
        composer.Focus(FocusState.Programmatic);
    }

    /// <summary>Words from a chat: a new session like the "+" button's, with the words waiting in the box (never sent).</summary>
    internal void StartFromChat(string words)
    {
        // The window may have just been made: the folder question is a dialog, and a dialog needs its XamlRoot,
        // which only exists once the window's content is loaded.
        if (Content is not FrameworkElement windowContent) return;
        if (windowContent.XamlRoot is null)
        {
            void Loaded(object sender, RoutedEventArgs e)
            {
                windowContent.Loaded -= Loaded;
                StartFromChat(words);
            }
            windowContent.Loaded += Loaded;
            return;
        }
        _ = Fill();
        async Task Fill()
        {
            // The home page stands in for the chat while no session is open: the box must be on screen for the words.
            LeaveHome();
            await NewSessionAsync();
            if (words.Length > 0)
            {
                var typed = composer.Text;
                if (string.IsNullOrWhiteSpace(typed)) composer.Text = words;
                // What the person already typed is kept: the words go after it, on a line of their own (as a drop does).
                else if (!typed.Contains(words, StringComparison.Ordinal)) composer.Text = typed.TrimEnd() + "\n" + words;
            }
            composer.Focus(FocusState.Programmatic);
            composer.SelectionLength = 0;
            composer.SelectionStart = composer.Text.Length;
        }
    }

    private void Remember(CodeSessionView session)
    {
        layout.Remember(session);
        save();
    }

    /// <summary>The session stays unread until it is opened again, even while it is the one on screen.</summary>
    private void MarkSessionUnread(long id)
    {
        if (id == code?.OpenId) keptUnread = id;
        board?.MarkUnread(id);
    }

    // ---------- the conversation (middle) ----------

    private FrameworkElement BuildTimeline()
    {
        timelineHint = Ui.Hint(Loc.T("workspace.chat_empty"), "Faint");
        timelineHint.HorizontalAlignment = HorizontalAlignment.Center;
        timelineHint.VerticalAlignment = VerticalAlignment.Center;
        timelineHint.TextAlignment = TextAlignment.Center;
        timelineHint.Margin = new Thickness(24);
        timelineScroll.Content = timelineStack;
        timelineScroll.FontFamily = ReadingFont;
        AutomationProperties.SetAutomationId(timelineStack, "WorkspaceTimeline");
        AutomationProperties.SetAutomationId(timelineScroll, "WorkspaceTimelineScroll");
        timelineScroll.ViewChanged += (_, e) =>
        {
            stickToBottom = timelineScroll.VerticalOffset >= timelineScroll.ScrollableHeight - 60;
            // The dot just pressed stays current through the glide (its intermediate offsets are not the
            // person scrolling); it is let go once the glide has arrived and the view moves away, or when
            // a glide the person interrupted ends somewhere else.
            if (railPinnedLine is not null && railTarget is { } target)
            {
                var away = Math.Abs(timelineScroll.VerticalOffset - target) > 4;
                if (!e.IsIntermediate && !away)
                {
                    railArrived = true;
                }
                else if (away && (railArrived || !e.IsIntermediate))
                {
                    railPinnedLine = null;
                    railTarget = null;
                    railArrived = false;
                }
            }
            UpdateRailCurrent();
        };
        timelineScroll.SizeChanged += (_, _) => MeasureRailSoon();
        AutomationProperties.SetAutomationId(stationRail, "WorkspaceStationRail");
        stationRail.SizeChanged += (_, _) => DrawRail();
        var holder = new Grid();
        holder.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        holder.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(timelineScroll, 1);
        holder.Children.Add(stationRail);
        holder.Children.Add(timelineScroll);
        Grid.SetColumnSpan(timelineHint, 2);
        holder.Children.Add(timelineHint);
        return holder;
    }

    private void PaintHeader()
    {
        var session = OpenSessionView;
        chatTitle.Text = session is null ? Loc.T("workspace.session_untitled") : session.Title.Length > 0 ? session.Title : Loc.T("workspace.session_untitled");
        AutomationProperties.SetAutomationId(chatTitle, "WorkspaceChatTitle");
        chatFolder.Text = FolderName(session?.Folder ?? root);
        PaintUsage();
        PaintComposer();
    }

    private void PaintChat()
    {
        PaintHeader();
        // The turn card's clock follows a turn as soon as it starts, without repainting the Usage pane.
        SyncTurnClock();
        var timeline = code?.Timeline;
        var open = timeline is not null;
        timelineHint.Visibility = open && (timeline!.Loaded || timeline.PendingList.Count > 0) && timeline.Lines().Count > 0 || timeline?.PermissionList.Count > 0 || timeline?.QuestionList.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        timelineHint.Text = timeline is { Gone: true } ? Loc.T("workspace.session_gone") : open && !timeline!.Loaded ? "" : Loc.T("workspace.chat_empty");
        UpdateHome();
        PaintQueue();
        if (sendButton is not null) PaintSend();
        var fresh = timeline is not null && timeline.SessionId != shownId;
        shownId = timeline?.SessionId ?? 0;
        if (fresh)
        {
            stickToBottom = true;
            // Another session: the dot pinned in the last one means nothing here, nor do its measured lines.
            railPinnedLine = null;
            railTarget = null;
            railArrived = false;
            railTops.Clear();
        }
        var follow = stickToBottom;
        if (timeline is not { Busy: true }) workingSince = null;
        PaintTodos(timeline);
        if (timeline is null || fresh) ClearTimeline();
        if (timeline is null)
        {
            BuildRail([]);
            MeasureRailSoon();
            return;
        }
        // Transcript view: what was said, not the commands run to say it (the rail follows the same list).
        LoadTurns();
        var lines = timeline.Lines(HasTurnBox)
            .Where(line => !(layout.TranscriptOnly && line is CodeLine.Command) && !CodeTodos.Hides(line))
            .Select(WithTurnVersion)
            .ToList();
        PaintLines(lines);
        BuildRail(ChatStations.Of(lines));
        MeasureRailSoon();
        var below = new List<(string Key, Func<FrameworkElement> Make)>();
        foreach (var request in timeline.PermissionList) below.Add(($"permission:{request.Id}", () => PermissionCard(request)));
        foreach (var request in timeline.QuestionList) below.Add(($"question:{request.Id}", () => QuestionCardFor(request)));
        foreach (var gone in questionCards.Keys.Where(id => timeline.QuestionList.All(request => request.Id != id)).ToList()) questionCards.Remove(gone);
        // With a step turning in the task list, a second "working" line says nothing more.
        if (timeline.Busy && timeline.PermissionList.Count == 0 && timeline.QuestionList.Count == 0 && !CodeTodos.Of(timeline.Lines()).Any(todo => todo.State == TodoState.Running))
        {
            below.Add(("working", () =>
            {
                var working = Ui.Hint(WorkingWords(), "Faint");
                AutomationProperties.SetAutomationId(working, "WorkspaceWorking");
                // The clock lives as long as the line does.
                var tick = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                tick.Tick += (_, _) => working.Text = WorkingWords();
                working.Loaded += (_, _) => tick.Start();
                working.Unloaded += (_, _) => tick.Stop();
                return working;
            }));
        }
        // The last word is a failure: one press asks the same thing again.
        if (!timeline.Busy && lines.Count > 0 && lines[^1] is CodeLine.Notice { Bad: true } && lines.OfType<CodeLine.User>().LastOrDefault(line => line.Failed is null) is { } asked)
            below.Add(($"again:{lines.Count}", () =>
            {
                var again = Ui.Button(Loc.T("failure.try_again"), () => code?.Send(asked.Text), id: "WorkspaceTryAgain");
                again.HorizontalAlignment = HorizontalAlignment.Left;
                return again;
            }));
        PaintBelow(below);
        if (follow) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => timelineScroll.ChangeView(null, timelineScroll.ScrollableHeight, null, true));
    }

    /// <summary>"Working…" and how long this turn has taken.</summary>
    private string WorkingWords()
    {
        if (code?.Timeline is not { Busy: true } timeline) return "";
        if (workingFor != timeline.SessionId || workingSince is null) (workingFor, workingSince) = (timeline.SessionId, DateTimeOffset.UtcNow);
        return Loc.T("workspace.working_for", ("time", TurnClock.Format(DateTimeOffset.UtcNow - workingSince.Value)));
    }

    private long workingFor;
    private DateTimeOffset? workingSince;

    /// <summary>What is typed. A WinUI text box ends its lines with a bare \r, which no model or Markdown reads as a new line.</summary>
    private string ComposerWords() => composer.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>The lines on screen, one child of the stack each, and the keys of what stands below them (cards, "working").</summary>
    private readonly List<CodeLine> drawnLines = [];
    private List<string> drawnBelow = [];

    private void ClearTimeline()
    {
        timelineStack.Children.Clear();
        drawnLines.Clear();
        drawnBelow = [];
    }

    /// <summary>
    /// Draws only what changed. A turn repaints many times a second; taking every line off and putting it back lost
    /// the words being selected and a press on a card that was under way. An answer that only grew keeps its control.
    /// </summary>
    private void PaintLines(IReadOnlyList<CodeLine> lines)
    {
        var at = 0;
        for (; at < drawnLines.Count && at < lines.Count; at++)
        {
            if (CodeLine.Same(drawnLines[at], lines[at])) continue;
            if (drawnLines[at] is not CodeLine.Reply || lines[at] is not CodeLine.Reply reply || timelineStack.Children[at] is not StackPanel { Children: [MessageText words] } holder) break;
            words.Text = reply.Text;
            AutomationProperties.SetName(holder, reply.Text);
            drawnLines[at] = reply;
        }
        for (var i = drawnLines.Count - 1; i >= at; i--) timelineStack.Children.RemoveAt(i);
        drawnLines.RemoveRange(at, drawnLines.Count - at);
        for (; at < lines.Count; at++)
        {
            timelineStack.Children.Insert(at, LineView(lines[at]));
            drawnLines.Add(lines[at]);
        }
    }

    /// <summary>The cards that wait for the person, under the lines: left alone while the same ones wait.</summary>
    private void PaintBelow(List<(string Key, Func<FrameworkElement> Make)> below)
    {
        var keys = below.ConvertAll(entry => entry.Key);
        if (keys.SequenceEqual(drawnBelow)) return;
        while (timelineStack.Children.Count > drawnLines.Count) timelineStack.Children.RemoveAt(timelineStack.Children.Count - 1);
        foreach (var entry in below) timelineStack.Children.Add(entry.Make());
        drawnBelow = keys;
    }

    /// <summary>
    /// The rail beside the chat: a line from the first dot to the last (never past them), one dot per thing
    /// said (subway style), each a jump to its line, and a branch peeling off where a fork left the session.
    /// Dots share the height evenly, so a long session shows every message at once without scrolling.
    /// A repaint that changed no station and no branch only renames the dots: nothing is rebuilt (and no
    /// tooltip being read is closed).
    /// </summary>
    private void BuildRail(IReadOnlyList<ChatStation> stations)
    {
        var branches = code?.OpenId is { } open && board is not null
            ? ChatBranches.Of(code.Timeline?.MessageList ?? [], board.Sessions, open)
            : [];
        var key = ChatStations.KeyOf(stations, branches);
        railBranches = branches;
        if (key == railKey)
        {
            UpdateRailNames(stations);
            return;
        }
        railKey = key;
        railStations = stations;
        stationRail.Visibility = stations.Count > 0 || branches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawRail();
        // A rail that was collapsed has no size until the layout after this paint: draw again then.
        if ((stations.Count > 0 || branches.Count > 0) && (stationRail.ActualWidth <= 0 || stationRail.ActualHeight < 8))
            DispatcherQueue.TryEnqueue(DrawRail);
    }

    /// <summary>The words of stations that stayed: the same dots, renamed (a streaming answer only grows).</summary>
    private void UpdateRailNames(IReadOnlyList<ChatStation> stations)
    {
        for (var at = 0; at < railDots.Count && at < railDrawn.Count && at < railTips.Count; at++)
        {
            var index = railDrawn[at];
            if (index < 0 || index >= stations.Count) continue;
            var station = stations[index];
            AutomationProperties.SetName(railDots[at], station.Preview);
            if (railTips[at].Text != station.Preview) railTips[at].Text = station.Preview;
        }
        railStations = stations;
    }

    /// <summary>Puts the dots, the branches and the line between the first and the last stop on the rail; again on resize.</summary>
    private void DrawRail()
    {
        stationRail.Children.Clear();
        railDots.Clear();
        railTips.Clear();
        var width = stationRail.ActualWidth;
        var height = stationRail.ActualHeight;
        railDrawn = ChatStations.Choose(railStations, height);
        if ((railStations.Count == 0 && railBranches.Count == 0) || width <= 0 || height < 8) return;
        // From a small margin at the top to one at the bottom: the first stop hugs the edge.
        const double margin = ChatStations.RailMargin;
        var span = Math.Max(0, height - margin * 2);
        var count = railDrawn.Count;
        double Y(int i) => count <= 1 ? height / 2 : margin + span * i / (count - 1);
        var mainX = 8.0;
        var top = count > 0 ? Y(0) : margin;
        var bottom = count > 0 ? Y(count - 1) : height - margin;

        // Branches first, so the main line stays on top: a fork leaves the line at its elbow and ends on a dot.
        var branchX = width - 5;
        var ordered = railBranches.OrderBy(branch => branch.At).ToList();
        // The elbow starts at the Y of the dot the fork left from (the start of the line before every dot).
        var spots = ordered.Select(branch =>
        {
            var at = ChatStations.LeaveIndex(railStations, railDrawn, branch.At);
            return at < 0 ? top : Y(at);
        }).ToList();
        // Keep the dots apart: push down what is too close, then pull the chain up away from the bottom.
        for (var i = 1; i < spots.Count; i++) spots[i] = Math.Max(spots[i], spots[i - 1] + 16);
        for (var i = spots.Count - 1; i >= 0; i--) spots[i] = Math.Min(spots[i], i == spots.Count - 1 ? height - margin : spots[i + 1] - 16);
        for (var i = 0; i < ordered.Count; i++)
        {
            var branch = ordered[i];
            var forkY = Math.Max(margin, spots[i]);
            var endY = Math.Min(height - margin, forkY + 10);
            var path = new Microsoft.UI.Xaml.Shapes.Polyline { Stroke = Theme.Brush("Violet"), StrokeThickness = 1.4, Opacity = 0.9, StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round };
            path.Points.Add(new Windows.Foundation.Point(mainX, forkY));
            path.Points.Add(new Windows.Foundation.Point(branchX - 3, forkY));
            path.Points.Add(new Windows.Foundation.Point(branchX, forkY + 3));
            path.Points.Add(new Windows.Foundation.Point(branchX, endY));
            stationRail.Children.Add(path);
            var dot = new Button
            {
                Width = 8,
                Height = 8,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0),
                Background = Theme.Brush("Violet"),
            };
            AutomationProperties.SetAutomationId(dot, $"WorkspaceBranch-{branch.SessionId}");
            AutomationProperties.SetName(dot, branch.Title);
            ToolTipService.SetToolTip(dot, new TextBlock
            {
                Text = branch.Below > 0 ? $"{branch.Title} (+{branch.Below})" : branch.Title,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 260,
                FontSize = 12,
            });
            var id = branch.SessionId;
            dot.Click += (_, _) => OpenCode(id);
            Canvas.SetLeft(dot, branchX - 4);
            Canvas.SetTop(dot, endY - 4);
            stationRail.Children.Add(dot);
        }

        // The line runs dot centre to dot centre: it never sticks out beyond the start or the end.
        if (count > 1)
            stationRail.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = mainX,
                X2 = mainX,
                Y1 = Y(0),
                Y2 = Y(count - 1),
                Stroke = Theme.Brush("Line"),
                StrokeThickness = 2,
            });
        for (var at = 0; at < count; at++)
        {
            var station = railStations[railDrawn[at]];
            // What was said is a big stop; a command or a notice is a small one.
            var big = station.Kind is "user" or "reply";
            var size = big ? 14.0 : 8.0;
            var dot = new Button
            {
                Width = size,
                Height = size,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(size / 2),
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Background = Theme.Brush(station.Kind switch
                {
                    "user" => "Accent", // a person's own words
                    "reply" => "Muted", // the agent's answer
                    "notice" => "Warn",
                    _ => "Faint", // a command run
                }),
            };
            AutomationProperties.SetAutomationId(dot, $"WorkspaceStation-{at}");
            AutomationProperties.SetName(dot, station.Preview);
            // Hover: the short summary of what that message is (kept as it grows, never replaced).
            var tip = new TextBlock { Text = station.Preview, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, FontSize = 12 };
            ToolTipService.SetToolTip(dot, tip);
            railTips.Add(tip);
            var line = station.Line;
            dot.Click += (_, _) => JumpToLine(line);
            Canvas.SetLeft(dot, mainX - size / 2);
            Canvas.SetTop(dot, Y(at) - size / 2);
            stationRail.Children.Add(dot);
            railDots.Add(dot);
        }
        UpdateRailCurrent();
        MeasureRailSoon();
    }

    /// <summary>The dot the person is at is outlined: the last line at or above the top of the view, or the one just pressed.</summary>
    private void UpdateRailCurrent()
    {
        if (railDots.Count == 0) return;
        var at = ChatStations.CurrentIndex(railTops, timelineScroll.VerticalOffset, timelineScroll.ScrollableHeight);
        if (railPinnedLine is { } pinned)
        {
            for (var i = 0; i < railDrawn.Count; i++)
            {
                if (railStations[railDrawn[i]].Line == pinned)
                {
                    at = i;
                    break;
                }
            }
        }
        at = Math.Clamp(at, 0, railDots.Count - 1);
        for (var i = 0; i < railDots.Count; i++)
            railDots[i].BorderBrush = i == at ? Theme.Brush("Ink") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <summary>Measures where the drawn stations' lines are, after the layout that put them there (not on every scroll tick).</summary>
    private void MeasureRailSoon()
    {
        if (measurePending) return;
        measurePending = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            measurePending = false;
            MeasureRail();
        });
    }

    private void MeasureRail()
    {
        railTops.Clear();
        var last = 0.0;
        foreach (var index in railDrawn)
        {
            var y = last;
            if (index >= 0 && index < railStations.Count
                && railStations[index].Line is var line && line >= 0 && line < timelineStack.Children.Count
                && timelineStack.Children[line] is FrameworkElement element && element.IsLoaded)
            {
                y = last = element.TransformToVisual(timelineStack).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            }
            railTops.Add(y);
        }
        UpdateRailCurrent();
    }

    /// <summary>Scrolls the chat to one line: the scrollbar is hard to aim, a station is not.</summary>
    private void JumpToLine(int index)
    {
        if (index < 0 || index >= timelineStack.Children.Count) return;
        var line = (FrameworkElement)timelineStack.Children[index];
        var y = line.TransformToVisual(timelineStack).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        stickToBottom = false; // the next paint keeps the place instead of jumping to the end
        var target = Math.Clamp(y - 12, 0, Math.Max(0, timelineScroll.ScrollableHeight));
        railPinnedLine = index;
        railTarget = target;
        railArrived = false;
        var animate = GraphicsSettings.Current.WinUiAnimations;
        timelineScroll.ChangeView(null, target, null, disableAnimation: !animate);
        UpdateRailCurrent();
    }

    /// <summary>The blocks the user opened, so a repaint (the next event of the turn) does not close them again.</summary>
    private readonly HashSet<string> openBlocks = new(StringComparer.Ordinal);

    private FrameworkElement OutputBlock(CodeLine.Command command)
    {
        var full = command.Output.TrimEnd();
        var preview = CodeFold.Preview(full);
        var text = Ui.Mono(preview, 12);
        text.Foreground = Theme.Brush("Muted");
        AutomationProperties.SetAutomationId(text, "WorkspaceOutput");
        // Some providers reuse call ids from turn to turn: the words themselves tell two blocks apart.
        return Block(text, $"{shownId}:{command.Id}:output:{full.GetHashCode()}", preview != full, open => text.Text = open ? full : preview);
    }

    private FrameworkElement DiffBlock(CodeLine.Command command, IReadOnlyList<DiffLine> diff)
    {
        var text = Ui.Mono("", 12);
        AutomationProperties.SetAutomationId(text, "WorkspaceDiff");
        void Fill(bool open)
        {
            text.Inlines.Clear();
            var shown = open ? diff.Count : Math.Min(diff.Count, CodeFold.Lines);
            for (var at = 0; at < shown; at++)
            {
                var (mark, brush) = diff[at].Kind switch
                {
                    DiffKind.Added => ("+ ", "Ok"),
                    DiffKind.Removed => ("- ", "Bad"),
                    DiffKind.File => ("", "Ink2"),
                    _ => ("  ", "Faint"),
                };
                if (at > 0) text.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = mark + diff[at].Text, Foreground = Theme.Brush(brush) });
            }
        }
        Fill(false);
        return Block(text, $"{shownId}:{command.Id}:diff:{diff.Count}:{diff[^1].GetHashCode()}", diff.Count > CodeFold.Lines, Fill);
    }

    /// <summary>The framed box under a command; a long one has a button that opens and closes it.</summary>
    private Border Block(TextBlock text, string key, bool long_, Action<bool> show)
    {
        var body = new StackPanel { Spacing = 4, Children = { text } };
        if (long_)
        {
            var toggle = new HyperlinkButton { Padding = new Thickness(0), FontSize = 12 };
            AutomationProperties.SetAutomationId(toggle, "WorkspaceFold");
            void Apply()
            {
                var open = openBlocks.Contains(key);
                show(open);
                toggle.Content = Loc.T(open ? "workspace.code_show_less" : "workspace.code_show_all");
            }
            toggle.Click += (_, _) =>
            {
                if (!openBlocks.Remove(key)) openBlocks.Add(key);
                Apply();
            };
            Apply();
            body.Children.Add(toggle);
        }
        return new Border
        {
            Child = body,
            Background = Theme.Brush("Bg"),
            BorderBrush = Theme.Brush("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(14, 0, 0, 0),
        };
    }

    /// <summary>The page a command just wrote (a game, a site), when it is there on this computer.</summary>
    private string? PageOf(CodeLine.Command command)
    {
        if (command.Diff?.LastOrDefault(line => line.Kind == DiffKind.File && IsPage(line.Text))?.Text is not { } written) return null;
        try
        {
            var path = System.IO.Path.GetFullPath(written, OpenSessionView?.Folder is { Length: > 0 } folder && Directory.Exists(folder) ? folder : root);
            return File.Exists(path) ? path : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private FrameworkElement LineView(CodeLine line)
    {
        switch (line)
        {
            case CodeLine.TurnEnd end:
                return TurnBox(end);
            case CodeLine.User user:
            {
                var words = new TextBlock { Text = user.Text, FontSize = ReadingSize, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.Brush(user.Failed is not null ? "Bad" : user.Mine ? "Muted" : "Ink"), FontWeight = FontWeights.SemiBold };
                var mark = new TextBlock { Text = "›", FontSize = ReadingSize, Foreground = Theme.Brush("Accent"), FontWeight = FontWeights.Bold };
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(words, 1);
                row.Children.Add(mark);
                row.Children.Add(words);
                AutomationProperties.SetAutomationId(row, "WorkspaceLine-user");
                if (user.Failed is null) return row;
                var why = Ui.Hint(user.Failed, "Bad");
                why.Margin = new Thickness(18, 0, 0, 0);
                return new StackPanel { Spacing = 2, Children = { row, why } };
            }
            case CodeLine.Reply reply:
            {
                // The chat page's own message control: tables, links that open and a copy button on code come with it.
                var text = new StackPanel { Children = { new MessageText { Text = reply.Text, TextSize = ReadingSize, FontFamily = ReadingFont } } };
                AutomationProperties.SetAutomationId(text, "WorkspaceLine-reply");
                // UI Automation reads the words of the reply as one piece (the blocks are only how it is drawn).
                AutomationProperties.SetName(text, reply.Text);
                return text;
            }
            case CodeLine.Command command:
            {
                var state = command.Ok switch { true => "Ok", false => "Bad", _ => "Faint" };
                var head = Ui.Mono($"$ {command.Line}", 13);
                head.Foreground = Theme.Brush(command.Ok == false ? "Bad" : "Ink2");
                head.FontWeight = FontWeights.SemiBold;
                var stack = new StackPanel { Spacing = 3 };
                AutomationProperties.SetAutomationId(stack, "WorkspaceLine-command");
                var top = Ui.Row(8, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Brush(state), VerticalAlignment = VerticalAlignment.Center }, head);
                stack.Children.Add(top);
                // A change that failed did not happen: drawing it green and red would say it did.
                if (command.Ok != false && command.Diff is { Count: > 0 } diff) stack.Children.Add(DiffBlock(command, diff));
                if (command.Output.Trim().Length > 0) stack.Children.Add(OutputBlock(command));
                if (command.Ok == true && PageOf(command) is { } page)
                {
                    var view = Ui.Button(Loc.T("workspace.view_page"), () => ViewPage(page), id: "WorkspaceViewWritten", tip: Loc.T("workspace.view_page_tip"));
                    view.HorizontalAlignment = HorizontalAlignment.Left;
                    stack.Children.Add(view);
                }
                return stack;
            }
            case CodeLine.Notice notice:
                return Ui.Hint(notice.Text, notice.Bad ? "Bad" : "Faint");
            default:
                return new Border();
        }
    }

    /// <summary>A question of the agent that waits for a yes or a no; the turn is paused until it is answered.</summary>
    // A repaint takes everything off the stack and puts it back: the same card goes back, with its tab and typed words.
    private readonly Dictionary<string, QuestionCard> questionCards = new(StringComparer.Ordinal);

    private FrameworkElement QuestionCardFor(QuestionRequest request)
    {
        var draft = code!.Drafts.For(request);
        if (!questionCards.TryGetValue(request.Id, out var card) || !ReferenceEquals(card.Draft, draft))
        {
            card = new QuestionCard { Answer = (id, answers) => code?.AnswerQuestion(id, answers), Draft = draft };
            questionCards[request.Id] = card;
        }
        card.KeepFocus();
        return card;
    }

    private FrameworkElement PermissionCard(PermissionRequest request)
    {
        // The same words as the chat's card.
        var words = new PermissionItem("", request, "", PermissionItem.DetailOf(request));
        var title = new TextBlock { Text = words.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap };
        // What exactly (the file, the command) always shows; the tool's name and raw input unfold.
        var what = Ui.Mono(words.Detail, 13);
        what.Visibility = words.HasDetail ? Visibility.Visible : Visibility.Collapsed;
        var raw = Ui.Mono(words.Raw);
        raw.Visibility = Visibility.Collapsed;
        var more = new HyperlinkButton { Content = Loc.T("common.raw_details"), FontSize = 12, Padding = new Thickness(0, 2, 0, 2), Visibility = words.HasRaw ? Visibility.Visible : Visibility.Collapsed };
        more.Click += (_, _) => raw.Visibility = raw.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetAutomationId(more, "WorkspacePermDetails");
        var buttons = Ui.Row(8,
            Ui.Button(Loc.T("workspace.perm_allow_once"), () => code?.Answer(request.Id, true), "pri", $"WorkspacePermAllow-{request.Id}"),
            request.NoGrant ? new Border() : Ui.Button(Loc.T("workspace.perm_allow_session"), () => code?.Answer(request.Id, true, "session"), "", $"WorkspacePermSession-{request.Id}"),
            Ui.Button(Loc.T("workspace.perm_deny"), () => code?.Answer(request.Id, false), "ghost", $"WorkspacePermDeny-{request.Id}"));
        var card = new Border
        {
            Child = new StackPanel { Spacing = 8, Children = { Ui.Hint(Loc.T("workspace.perm_title"), "Warn"), title, what, more, raw, buttons } },
            Background = Theme.Brush("Bg"),
            BorderBrush = Theme.Brush("Warn"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
        };
        AutomationProperties.SetAutomationId(card, "WorkspacePermission");
        return card;
    }

    // ---------- the composer acts on the open session ----------

    /// <summary>Send puts the words in the open session, or starts one in the project folder with them.</summary>
    private void SendCurrent()
    {
        if (board is null || code is null) return;
        var text = ComposerWords();
        if (text.Length == 0) return;
        codeProblem.Visibility = Visibility.Collapsed;
        if (code.Timeline is not null)
        {
            if (!code.Send(text)) return;
            composer.Text = "";
            keptUnread = null;
            // The model last talked to is the one the next new session starts with.
            if (OpenSessionView is { } used) Remember(used);
            return;
        }
        if (firstMessage is not null) return;
        firstMessage = text;
        composingNew = true;
        composer.Text = "";
        board.Create(root,
            mode: layout.ChatMode,
            model: layout.ChatModel.Length > 0 ? layout.ChatModel : null,
            effort: layout.ChatEffort.Length > 0 ? layout.ChatEffort : null,
            confirm: layout.ChatMode == ChatModes.Bypass,
            extraFolders: layout.ExtraFoldersOf(root));
    }

    private void PaintSend()
    {
        if (sendButton is null) return;
        var busy = code?.Timeline is { Busy: true };
        // While the agent works the button stops it, until something is typed: then it sends (to the queue) and stop stands beside it.
        var stops = busy && ComposerWords().Length == 0;
        if (stopButton is not null) stopButton.Visibility = busy && !stops ? Visibility.Visible : Visibility.Collapsed;
        sendButton.Content = new FontIcon { Glyph = stops ? "" : "", FontSize = 13 };
        var label = Loc.T(stops ? "workspace.composer_stop" : "workspace.composer_send");
        composer.PlaceholderText = Loc.T(busy ? "workspace.composer_busy" : "workspace.composer_placeholder");
        AutomationProperties.SetName(sendButton, label);
        ToolTipService.SetToolTip(sendButton, label);
    }

    private void SendOrStop()
    {
        if (code?.Timeline is { Busy: true } && ComposerWords().Length == 0) code.Abort();
        else SendCurrent();
    }

    // ---------- the session's menu ----------

    private async Task RenameSession(CodeSessionView session)
    {
        var box = new TextBox { Text = session.Title, SelectionStart = 0, SelectionLength = session.Title.Length };
        AutomationProperties.SetAutomationId(box, "WorkspaceRenameBox");
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.rename_title"),
            Content = box,
            PrimaryButtonText = Loc.T("common.save"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ask.ShowAsync() == ContentDialogResult.Primary && box.Text.Trim().Length > 0) board?.Rename(session.Id, box.Text.Trim());
    }

    private async Task DeleteSession(CodeSessionView session)
    {
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.delete_title"),
            Content = Loc.T("workspace.delete_text"),
            PrimaryButtonText = Loc.T("common.delete"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
        board?.Delete(session.Id);
        if (code?.OpenId == session.Id) code.Close();
        PaintChat();
    }

    /// <summary>What a menu item that has no feature behind it yet says.</summary>
    private async Task NotBuilt(string what)
    {
        await new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = what,
            Content = Loc.T("workspace.not_built"),
            CloseButtonText = Loc.T("common.close"),
        }.ShowAsync();
    }
}
