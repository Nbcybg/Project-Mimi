using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;

namespace Mimi.App.Views;

/// <summary>
/// The box under an answer that changed files: what changed, and Undo / Redo (founder/undo-design.md). The record
/// is the PC agent's, on this computer; only a press here ever asks it to write.
/// </summary>
internal sealed partial class Workspace
{
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(30);

    private long turnSession;
    private readonly Dictionary<string, TurnView> turnViews = [];
    /// <summary>Turns asked about, and when to ask again (never, once there is a record or a clear "no").</summary>
    private readonly Dictionary<string, DateTime> turnAsked = [];
    /// <summary>Why a turn has no record: true when the helper is not running.</summary>
    private readonly Dictionary<string, bool> turnMissing = [];
    private readonly Dictionary<string, int> turnVersions = [];
    /// <summary>Kept because every repaint asks, and reading the edit calls again each time adds up.</summary>
    private readonly Dictionary<string, IReadOnlyList<TurnChange>> turnEdits = [];
    private readonly Dictionary<string, List<string>> turnSaid = [];
    private readonly HashSet<string> turnWorking = [];

    private static string Why(string? code) => code switch
    {
        "no-git" => Loc.T("turns.why_no_git"),
        "git" => Loc.T("turns.why_git"),
        "too-many" => Loc.T("turns.why_too_many"),
        "too-big" => Loc.T("turns.why_too_big"),
        "slow" => Loc.T("turns.why_slow"),
        "disk" => Loc.T("turns.why_disk"),
        "big" => Loc.T("turns.why_big"),
        "link" => Loc.T("turns.why_link"),
        "unreadable" => Loc.T("turns.why_unreadable"),
        "existed" => Loc.T("turns.why_existed"),
        _ => Loc.T("turns.why_failed"),
    };

    private static string Note(string note) => note switch
    {
        "background" => Loc.T("turns.note_background"),
        "outside-folder" => Loc.T("turns.note_outside_folder"),
        "commit" => Loc.T("turns.note_commit"),
        "nested" => Loc.T("turns.note_nested"),
        "unfinished" => Loc.T("turns.note_unfinished"),
        _ => note,
    };

    private static string Problem(string? error) => error switch
    {
        "gone" => Loc.T("turns.err_gone"),
        "busy" => Loc.T("turns.err_busy"),
        "disk" => Loc.T("turns.err_disk"),
        "damaged" => Loc.T("turns.err_damaged"),
        "off" => Loc.T("turns.err_off"),
        "timeout" => Loc.T("turns.err_timeout"),
        _ => Loc.T("turns.err_failed"),
    };

    private void WatchTurns()
    {
        if (turnUndo is not { } helper) return;
        void Changed(string turn) => DispatcherQueue.TryEnqueue(() =>
        {
            if (turnAsked.ContainsKey(turn)) _ = AskTurns([turn]);
        });
        helper.Changed += Changed;
        Closed += (_, _) => helper.Changed -= Changed;
    }

    /// <summary>Asks about the stored turns not asked about yet. Cheap: it runs at every repaint.</summary>
    private void LoadTurns()
    {
        if (turnUndo is null || code?.Timeline is not { } timeline) return;
        if (timeline.SessionId != turnSession)
        {
            turnSession = timeline.SessionId;
            turnViews.Clear();
            turnAsked.Clear();
            turnMissing.Clear();
            turnSaid.Clear();
            turnEdits.Clear();
        }
        var now = DateTime.UtcNow;
        var ids = timeline.MessageList.Select(message => message.TraceId).OfType<string>().Distinct()
            .Where(turn => !turnAsked.TryGetValue(turn, out var again) || again <= now).ToList();
        if (ids.Count > 0) _ = AskTurns(ids);
    }

    private async Task AskTurns(IReadOnlyList<string> ids)
    {
        if (turnUndo is null) return;
        foreach (var turn in ids) turnAsked[turn] = DateTime.MaxValue;
        var reply = await turnUndo.Ask("list", turns: ids);
        var changed = false;
        foreach (var turn in ids)
        {
            turnEdits.Remove(turn);
            if (reply.Turns.FirstOrDefault(view => view.Turn == turn) is { } view)
            {
                turnViews[turn] = view;
                turnMissing.Remove(turn);
            }
            else
            {
                turnViews.Remove(turn);
                turnMissing[turn] = !reply.Ok;
                // The helper may only be starting: look again at a later repaint.
                if (!reply.Ok) turnAsked[turn] = DateTime.UtcNow + AskAgainAfter;
            }
            if (!HasTurnBox(turn)) continue;
            TurnTouched(turn);
            changed = true;
        }
        if (changed) PaintChat();
    }

    private void TurnTouched(string turn) => turnVersions[turn] = turnVersions.GetValueOrDefault(turn) + 1;

    private CodeLine WithTurnVersion(CodeLine line) =>
        line is CodeLine.TurnEnd end ? end with { Version = turnVersions.GetValueOrDefault(end.Turn) } : line;

    /// <summary>The files the turn's stored edit calls name, for a turn this computer has no record of.</summary>
    private IReadOnlyList<TurnChange> EditsOf(string turn) =>
        turnEdits.TryGetValue(turn, out var known) ? known
        : turnEdits[turn] = TurnChanges.Of((code?.Timeline?.MessageList ?? []).Where(message => message.TraceId == turn).SelectMany(CodeTimeline.LinesOf).ToList());

    private bool HasTurnBox(string turn)
    {
        if (code?.Timeline is not { } timeline || (timeline.Busy && timeline.MessageList.LastOrDefault()?.TraceId == turn)) return false;
        if (turnViews.TryGetValue(turn, out var view)) return view.Files.Count > 0 || view.Notes.Contains("not-covered") || view.Notes.Contains("unfinished");
        return turnMissing.ContainsKey(turn) && EditsOf(turn).Count > 0;
    }

    private FrameworkElement TurnBox(CodeLine.TurnEnd end)
    {
        var turn = end.Turn;
        var view = turnViews.GetValueOrDefault(turn);
        var edits = view is null ? EditsOf(turn) : [];
        var open = openBlocks.Contains($"turn:{turn}");
        var body = new StackPanel { Spacing = 4 };
        TextBlock Line(string text, string brush = "Muted") => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.Brush(brush) };

        var files = view?.Files.Count ?? edits.Count;
        var title = files > 0 ? Loc.T("turns.changed_files", ("n", files)) : Loc.T("turns.nothing_kept_title");
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new FontIcon { Glyph = open ? "\uE70D" : "\uE76C", FontSize = 10, Foreground = Theme.Brush("Muted") });
        head.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink") });
        if (files > 0) head.Children.Add(CountsView(new FileCounts(view?.Added ?? edits.Sum(file => file.Added), view?.Removed ?? edits.Sum(file => file.Removed))));
        var header = new Button { Content = head, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        AutomationProperties.SetAutomationId(header, $"WorkspaceTurnBox-{turn}");
        AutomationProperties.SetName(header, $"{title} +{view?.Added ?? edits.Sum(file => file.Added)} -{view?.Removed ?? edits.Sum(file => file.Removed)}");
        header.Click += (_, _) =>
        {
            if (!openBlocks.Remove($"turn:{turn}")) openBlocks.Add($"turn:{turn}");
            TurnTouched(turn);
            PaintChat();
        };
        body.Children.Add(header);

        if (open && view is not null)
        {
            foreach (var file in view.Files)
            {
                var name = file.Kind == "renamed" && file.From is { } from ? $"{from} → {file.Name}" : file.Name;
                var tag = file.State == "blocked" ? Loc.T("turns.blocked", ("why", Why(file.Why)))
                    : file.State == "done" ? Loc.T("turns.undone_tag")
                    : file.Kind == "added" ? Loc.T("turns.new") : file.Kind == "deleted" ? Loc.T("turns.deleted") : "";
                var row = TurnRow(name, tag, new FileCounts(file.Added, file.Removed), () => _ = ShowTurnDiff(view, file));
                AutomationProperties.SetAutomationId(row, $"WorkspaceTurnFile-{file.Name}");
                body.Children.Add(row);
            }
            body.Children.Add(Line(Loc.T("turns.ignored_not_covered"), "Faint"));
        }
        else if (open)
        {
            foreach (var edit in edits)
            {
                body.Children.Add(TurnRow(edit.Path, "", new FileCounts(edit.Added, edit.Removed), () =>
                {
                    changesOfTurn = true;
                    SelectTab(DockTabs.Changes);
                    if (changesSource is not null) changesSource.Text = Loc.T("workspace.changes_source_chosen");
                    diffText.Text = edit.Text;
                    diffText.Visibility = Visibility.Visible;
                }));
            }
        }

        if (view is null)
        {
            body.Children.Add(Line(turnMissing.GetValueOrDefault(turn) ? Loc.T("turns.no_helper") : Loc.T("turns.no_record"), "Warn"));
        }
        else
        {
            if (view.Undone?.Interrupted == true) body.Children.Add(Line(Loc.T("turns.interrupted", ("dir", view.Undone.BackupDir)), "Bad"));
            foreach (var note in view.Notes)
            {
                body.Children.Add(Line(note == "not-covered" ? Loc.T("turns.note_not_covered", ("why", Why(view.NoteDetail))) : Note(note), "Warn"));
            }
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Add(string words, string id, Func<Task> run)
        {
            var button = Ui.Button(words, () => _ = run(), "", $"{id}-{turn}");
            button.IsEnabled = !turnWorking.Contains(turn);
            buttons.Children.Add(button);
        }
        if (view?.CanUndo == true) Add(Loc.T("turns.undo"), "WorkspaceTurnUndo", () => RestoreTurn(turn, "undo"));
        if (view?.CanRedo == true) Add(Loc.T("turns.redo"), "WorkspaceTurnRedo", () => RestoreTurn(turn, "redo"));
        if (open && view is not null) Add(Loc.T("turns.clear"), "WorkspaceTurnClear", () => ClearTurns(turn));
        if (buttons.Children.Count > 0) body.Children.Add(buttons);
        foreach (var said in turnSaid.GetValueOrDefault(turn) ?? []) body.Children.Add(Line(said, "Ink"));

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

    /// <summary>One file of a turn: a button, so that the keyboard reaches it too.</summary>
    private static Button TurnRow(string name, string tag, FileCounts counts, Action press)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = name, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("Ink") };
        var state = new TextBlock { Text = tag, FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        var numbers = CountsView(counts);
        Grid.SetColumn(state, 1);
        Grid.SetColumn(numbers, 2);
        grid.Children.Add(label);
        grid.Children.Add(state);
        grid.Children.Add(numbers);
        var row = new Button { Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 2, 4, 2), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(row, name);
        row.Click += (_, _) => press();
        return row;
    }

    /// <summary>The turn's files in the Changes tab, with the pressed one's diff under them.</summary>
    private async Task ShowTurnDiff(TurnView view, TurnFile file)
    {
        if (turnUndo is null) return;
        var reply = await turnUndo.Ask("diff", view.Turn, path: file.Path);
        changesOfTurn = true;
        SelectTab(DockTabs.Changes);
        if (changesSource is not null) changesSource.Text = Loc.T("workspace.changes_source_chosen");
        changesList.Children.Clear();
        foreach (var other in view.Files)
        {
            var row = TurnRow(other.Name, "", new FileCounts(other.Added, other.Removed), () => _ = ShowTurnDiff(view, other));
            row.Padding = new Thickness(12, 4, 12, 4);
            changesList.Children.Add(row);
        }
        changesAdded.Text = view.Added > 0 ? $"+{view.Added}" : "";
        changesRemoved.Text = view.Removed > 0 ? $"-{view.Removed}" : "";
        changesStatus.Text = Loc.T("turns.changed_files", ("n", view.Files.Count));
        diffText.Text = !reply.Ok ? Loc.T("turns.err_gone")
            : file.Binary ? Loc.T("turns.binary")
            : reply.Truncated ? $"{reply.Diff}\n{Loc.T("turns.truncated")}"
            : reply.Diff ?? "";
        diffText.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(diffText, "WorkspaceTurnDiff");
    }

    private async Task<ContentDialogResult> AskPerson(string title, string text, string primary, string? secondary, ContentDialogButton initial)
    {
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = title,
            Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } },
            PrimaryButtonText = primary,
            SecondaryButtonText = secondary ?? "",
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = initial,
        };
        return await ask.ShowAsync();
    }

    private async Task RestoreTurn(string turn, string action)
    {
        if (turnUndo is null || !turnWorking.Add(turn)) return;
        try
        {
            if (code?.Timeline?.Busy == true)
            {
                Say(turn, [Loc.T("turns.wait_turn")]);
                return;
            }
            Say(turn, []);
            // Fresh: a file may have been saved since the box was drawn.
            var list = await turnUndo.Ask("list", turns: [turn]);
            if (list.Turns.FirstOrDefault(entry => entry.Turn == turn) is not { } view)
            {
                Say(turn, [list.Ok ? Loc.T("turns.err_gone") : Loc.T("turns.err_off")]);
                return;
            }
            turnViews[turn] = view;
            IReadOnlyList<string>? force = null;
            // Only an undo has files the person can have changed against it; a redo's are found by the helper.
            if (action == "undo" && view.Undone?.Interrupted != true && view.Changed is { Count: > 0 } changed)
            {
                var names = string.Join("\n", changed.Select(file => file.Name));
                var answer = await AskPerson(Loc.T("turns.conflict_title"), Loc.T("turns.conflict_text", ("files", names)), Loc.T("turns.conflict_keep"), Loc.T("turns.conflict_overwrite"), ContentDialogButton.Primary);
                if (answer == ContentDialogResult.None) return;
                if (answer == ContentDialogResult.Secondary) force = changed.Select(file => file.Path).ToList();
            }
            var reply = await turnUndo.Ask(action, turn, force: force);
            if (reply.Turns.FirstOrDefault(entry => entry.Turn == turn) is { } after) turnViews[turn] = after;
            Say(turn, Words(action, reply));
        }
        catch (Exception error)
        {
            // Nobody waits for this task: an error that got out would end the app.
            Say(turn, [error.Message]);
        }
        finally
        {
            turnWorking.Remove(turn);
            TurnTouched(turn);
            PaintChat();
        }
    }

    private void Say(string turn, List<string> lines)
    {
        turnSaid[turn] = lines;
        TurnTouched(turn);
        PaintChat();
    }

    private static List<string> Words(string action, TurnReply reply)
    {
        var said = new List<string>();
        var locked = string.Join(", ", reply.Locked);
        if (!reply.Ok)
        {
            said.Add(reply.Error == "locked" ? Loc.T("turns.err_locked", ("files", locked))
                : reply.Error == "failed" && reply.Locked.Count > 0 ? Loc.T("turns.err_stuck", ("files", locked))
                : Problem(reply.Error));
        }
        else
        {
            said.Add(reply.Done.Count == 0 ? Loc.T("turns.nothing_done")
                : action == "undo" ? Loc.T("turns.done_undo", ("n", reply.Done.Count))
                : Loc.T("turns.done_redo", ("n", reply.Done.Count)));
            string Names(string why) => string.Join(", ", reply.Skipped.Where(file => file.Why == why).Select(file => file.Name));
            if (Names("changed") is { Length: > 0 } changed) said.Add(Loc.T("turns.skipped_changed", ("files", changed)));
            if (Names("blocked") is { Length: > 0 } blocked) said.Add(Loc.T("turns.skipped_blocked", ("files", blocked)));
        }
        if (reply.BackupDir is { } dir) said.Add(Loc.T("turns.backup", ("dir", dir)));
        return said;
    }

    private async Task ClearTurns(string turn)
    {
        if (turnUndo is null) return;
        try
        {
            var answer = await AskPerson(Loc.T("turns.clear_title"), Loc.T("turns.clear_text"), Loc.T("turns.clear_confirm"), null, ContentDialogButton.Close);
            if (answer != ContentDialogResult.Primary) return;
            var reply = await turnUndo.Ask("clear");
            if (!reply.Ok)
            {
                Say(turn, [Problem(reply.Error)]);
                return;
            }
            turnViews.Clear();
            turnAsked.Clear();
            turnMissing.Clear();
            turnSaid.Clear();
            PaintChat();
        }
        catch (Exception error)
        {
            Say(turn, [error.Message]);
        }
    }
}
