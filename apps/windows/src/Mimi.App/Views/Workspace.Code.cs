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
    private readonly TextBox sessionSearch = new() { FontSize = 12.5, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly StackPanel timelineStack = new() { Spacing = 10, Padding = new Thickness(18, 14, 18, 14), MaxWidth = 900 };
    private readonly ScrollViewer timelineScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
    private readonly TextBlock chatTitle = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock codeProblem = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 6, 14, 0), Visibility = Visibility.Collapsed };
    private TextBlock timelineHint = new();
    private Button? sendButton;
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
            words.Children.Add(new TextBlock { Text = Loc.T("workspace.job_title", ("title", job.Title)), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var used = Loc.T("workspace.job_used", ("round", job.Round), ("tokens", job.Tokens.ToString("N0")), ("max", job.MaxTokens.ToString("N0")));
            var money = job.CostUsd > 0 ? $" · ${job.CostUsd:0.00}" : "";
            words.Children.Add(new TextBlock { Text = $"{JobState(job)} · {used}{money}", FontSize = 11.5, Foreground = Theme.Brush(job.State == "paused" ? "Warn" : "Muted"), TextWrapping = TextWrapping.Wrap });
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

    private void RepaintTick(DispatcherQueueTimer sender, object args) => PaintChat();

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
        AutomationProperties.SetAutomationId(timelineStack, "WorkspaceTimeline");
        timelineScroll.ViewChanged += (_, _) => stickToBottom = timelineScroll.VerticalOffset >= timelineScroll.ScrollableHeight - 60;
        var holder = new Grid();
        holder.Children.Add(timelineScroll);
        holder.Children.Add(timelineHint);
        return holder;
    }

    private void PaintHeader()
    {
        var session = OpenSessionView;
        chatTitle.Text = session is null ? Loc.T("workspace.session_untitled") : session.Title.Length > 0 ? session.Title : Loc.T("workspace.session_untitled");
        chatFolder.Text = FolderName(session?.Folder ?? root);
        PaintUsage();
        PaintComposer();
    }

    private void PaintChat()
    {
        PaintHeader();
        var timeline = code?.Timeline;
        var open = timeline is not null;
        timelineHint.Visibility = open && (timeline!.Loaded || timeline.PendingList.Count > 0) && timeline.Lines().Count > 0 || timeline?.PermissionList.Count > 0 || timeline?.QuestionList.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        timelineHint.Text = timeline is { Gone: true } ? Loc.T("workspace.session_gone") : open && !timeline!.Loaded ? "" : Loc.T("workspace.chat_empty");
        UpdateHome();
        PaintQueue();
        if (sendButton is not null) PaintSend();
        var fresh = timeline is not null && timeline.SessionId != shownId;
        shownId = timeline?.SessionId ?? 0;
        if (fresh) stickToBottom = true;
        var follow = stickToBottom;
        PaintTodos(timeline);
        timelineStack.Children.Clear();
        if (timeline is null) return;
        foreach (var line in timeline.Lines())
        {
            // Transcript view: what was said, not the commands run to say it.
            if (layout.TranscriptOnly && line is CodeLine.Command) continue;
            if (CodeTodos.Hides(line)) continue;
            timelineStack.Children.Add(LineView(line));
        }
        foreach (var request in timeline.PermissionList) timelineStack.Children.Add(PermissionCard(request));
        foreach (var request in timeline.QuestionList) timelineStack.Children.Add(QuestionCardFor(request));
        foreach (var gone in questionCards.Keys.Where(id => timeline.QuestionList.All(request => request.Id != id)).ToList()) questionCards.Remove(gone);
        // With a step turning in the task list, a second "working" line says nothing more.
        if (timeline.Busy && timeline.PermissionList.Count == 0 && timeline.QuestionList.Count == 0 && !CodeTodos.Of(timeline.Lines()).Any(todo => todo.State == TodoState.Running))
        {
            var working = Ui.Hint(Loc.T("workspace.code_working"), "Faint");
            AutomationProperties.SetAutomationId(working, "WorkspaceWorking");
            timelineStack.Children.Add(working);
        }
        if (follow) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => timelineScroll.ChangeView(null, timelineScroll.ScrollableHeight, null, true));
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

    private FrameworkElement LineView(CodeLine line)
    {
        switch (line)
        {
            case CodeLine.User user:
            {
                var words = new TextBlock { Text = user.Text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.Brush(user.Failed is not null ? "Bad" : user.Mine ? "Muted" : "Ink"), FontWeight = FontWeights.SemiBold };
                var mark = new TextBlock { Text = "›", FontSize = 14, Foreground = Theme.Brush("Accent"), FontWeight = FontWeights.Bold };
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
                var text = MarkdownView(reply.Text, 13.5);
                AutomationProperties.SetAutomationId(text, "WorkspaceLine-reply");
                // UI Automation reads the words of the reply as one piece (the blocks are only how it is drawn).
                AutomationProperties.SetName(text, reply.Text);
                return text;
            }
            case CodeLine.Command command:
            {
                var state = command.Ok switch { true => "Ok", false => "Bad", _ => "Faint" };
                var head = Ui.Mono($"$ {command.Line}", 12.5);
                head.Foreground = Theme.Brush(command.Ok == false ? "Bad" : "Ink2");
                head.FontWeight = FontWeights.SemiBold;
                var stack = new StackPanel { Spacing = 3 };
                AutomationProperties.SetAutomationId(stack, "WorkspaceLine-command");
                var top = Ui.Row(8, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Brush(state), VerticalAlignment = VerticalAlignment.Center }, head);
                stack.Children.Add(top);
                // A change that failed did not happen: drawing it green and red would say it did.
                if (command.Ok != false && command.Diff is { Count: > 0 } diff) stack.Children.Add(DiffBlock(command, diff));
                if (command.Output.Trim().Length > 0) stack.Children.Add(OutputBlock(command));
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
        var what = request.Summary.Length > 0 ? request.Summary : request.Tool;
        var title = Ui.Mono($"{request.Tool}  ·  {what}", 12.5);
        title.FontWeight = FontWeights.SemiBold;
        title.Foreground = Theme.Brush("Ink");
        var buttons = Ui.Row(8,
            Ui.Button(Loc.T("workspace.perm_allow_once"), () => code?.Answer(request.Id, true), "pri", $"WorkspacePermAllow-{request.Id}"),
            request.NoGrant ? new Border() : Ui.Button(Loc.T("workspace.perm_allow_session"), () => code?.Answer(request.Id, true, "session"), "", $"WorkspacePermSession-{request.Id}"),
            Ui.Button(Loc.T("workspace.perm_deny"), () => code?.Answer(request.Id, false), "ghost", $"WorkspacePermDeny-{request.Id}"));
        var card = new Border
        {
            Child = new StackPanel { Spacing = 8, Children = { Ui.Hint(Loc.T("workspace.perm_title"), "Warn"), title, buttons } },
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
        var text = composer.Text.Trim();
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
        sendButton.Content = new FontIcon { Glyph = busy ? "" : "", FontSize = 13 };
        var label = Loc.T(busy ? "workspace.composer_stop" : "workspace.composer_send");
        composer.PlaceholderText = Loc.T(busy ? "workspace.composer_busy" : "workspace.composer_placeholder");
        AutomationProperties.SetName(sendButton, label);
        ToolTipService.SetToolTip(sendButton, label);
    }

    private void SendOrStop()
    {
        if (code?.Timeline is { Busy: true }) code.Abort();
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
