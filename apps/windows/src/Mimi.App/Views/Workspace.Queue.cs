using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// The composer's keys and what goes with them: the queue of messages waiting for the turn to end, "fork and send",
/// and the folders a session works in besides its project folder.
/// </summary>
internal sealed partial class Workspace
{
    private readonly StackPanel queueBox = new() { Spacing = 4, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock extraLabel = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private Flyout? extraFlyout;
    /// <summary>The words of a fork that has not arrived yet, to give back if the core refuses it.</summary>
    private string? forkText;

    private static bool Held(Windows.System.VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>
    /// Enter and Ctrl+Enter send (a session still working puts the words in its queue), Ctrl+Alt+Enter forks the session
    /// and sends in the fork, Shift+Enter makes a new line.
    /// </summary>
    private void ComposerKey(object sender, KeyRoutedEventArgs e)
    {
        if (SlashKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Windows.System.VirtualKey.Enter || Held(Windows.System.VirtualKey.Shift)) return;
        e.Handled = true;
        if (Held(Windows.System.VirtualKey.Control) && Held(Windows.System.VirtualKey.Menu)) ForkAndSend();
        else SendCurrent();
    }

    private void ForkAndSend()
    {
        // With no session open there is nothing to copy: the words start a new one.
        if (code?.Timeline is null)
        {
            SendCurrent();
            return;
        }
        var text = composer.Text.Trim();
        if (text.Length == 0 || forkText is not null) return;
        codeProblem.Visibility = Visibility.Collapsed;
        if (!code.ForkSend(text)) return;
        forkText = text;
        openCreated = true;
        composer.Text = "";
    }

    // ---------- the queue ----------

    /// <summary>What the queue box was last built from.</summary>
    private string? paintedQueue;

    private void PaintQueue()
    {
        var items = code?.Timeline is null ? [] : code.Queue;
        // Built again only when the queue changes: every frame of the session repaints the page, and rows that
        // are replaced each time leave UI Automation (a screen reader) holding removed ones, sized 0 by 0.
        var shown = string.Join('\u001f', items.Select(item => $"{item.Id}\u001e{item.Paused}\u001e{item.Text}").Prepend(Theme.Current));
        if (shown == paintedQueue) return;
        paintedQueue = shown;
        queueBox.Children.Clear();
        queueBox.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) return;
        var paused = items.Any(item => item.Paused);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = Loc.T(paused ? "workspace.queue_paused" : "workspace.queue_title", ("n", items.Count)), FontSize = 12, Foreground = Theme.Brush(paused ? "Warn" : "Faint"), VerticalAlignment = VerticalAlignment.Center });
        if (paused)
        {
            var resume = Ui.Button(Loc.T("workspace.queue_resume"), () => code?.ResumeQueue(), "ghost", "WorkspaceQueueResume");
            Grid.SetColumn(resume, 1);
            head.Children.Add(resume);
        }
        queueBox.Children.Add(head);
        var list = new StackPanel { Spacing = 4 };
        foreach (var item in items)
        {
            var words = new TextBlock { Text = item.Text.ReplaceLineEndings(" "), FontSize = 13, Foreground = Theme.Brush("Ink2"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(words, item.Text);
            var remove = SmallButton("", Loc.T("workspace.queue_remove"), $"WorkspaceQueueRemove-{item.Id}");
            var id = item.Id;
            remove.Click += (_, _) => code?.CancelQueued(id);
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(remove, 1);
            line.Children.Add(words);
            line.Children.Add(remove);
            list.Children.Add(new Border { Child = line, Padding = new Thickness(10, 1, 4, 1), CornerRadius = new CornerRadius(8), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1) });
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(scroll, "WorkspaceQueue");
        queueBox.Children.Add(scroll);
    }

    // ---------- the folders besides the project folder ----------

    /// <summary>The open session's added folders, or the ones a new session of this project starts with.</summary>
    private IReadOnlyList<string> AddedFolders => OpenSessionView is { } open ? open.ExtraFolderList : layout.ExtraFoldersOf(root);

    private string MainFolder => OpenSessionView is { Folder.Length: > 0 } open ? open.Folder : root;

    private Button ExtraFoldersButton()
    {
        extraLabel.Foreground = Theme.Brush("Muted");
        var button = Picker(Ui.Row(6, new FontIcon { Glyph = "", FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center }, extraLabel), "WorkspaceExtraFolders", Loc.T("workspace.extra_tip"));
        var panel = new StackPanel { Spacing = 2, Width = 420, Padding = new Thickness(8) };
        extraFlyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Top, FlyoutPresenterStyle = FlatPopup() };
        extraFlyout.Opening += (_, _) => FillExtraFolders(panel);
        button.Flyout = extraFlyout;
        return button;
    }

    private void PaintExtraFolders()
    {
        var count = AddedFolders.Count;
        extraLabel.Text = count == 0 ? Loc.T("workspace.extra_none") : Loc.T("workspace.extra_count", ("n", count));
    }

    private void FillExtraFolders(StackPanel panel)
    {
        panel.Children.Clear();
        panel.Children.Add(Heading(Loc.T("workspace.extra_main")));
        panel.Children.Add(new TextBlock { Text = MainFolder, FontSize = 13, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 0) });
        panel.Children.Add(Heading(Loc.T("workspace.extra_title")));
        var folders = AddedFolders;
        for (var i = 0; i < folders.Count; i++)
        {
            var folder = folders[i];
            var words = new TextBlock { Text = folder, FontSize = 13, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(words, folder);
            var remove = SmallButton("", Loc.T("workspace.extra_remove"), $"WorkspaceExtraRemove-{i}");
            remove.Click += (_, _) =>
            {
                SetAddedFolders(AddedFolders.Where(other => other != folder).ToList());
                extraFlyout?.Hide();
            };
            var line = new Grid { ColumnSpacing = 8, Margin = new Thickness(8, 0, 0, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(remove, 1);
            line.Children.Add(words);
            line.Children.Add(remove);
            panel.Children.Add(line);
        }
        var add = Row("WorkspaceExtraAdd", false, Loc.T("workspace.extra_add"), null, () =>
        {
            extraFlyout?.Hide();
            _ = AddExtraFolder();
        });
        add.IsEnabled = folders.Count < 8;
        panel.Children.Add(add);
    }

    private async Task AddExtraFolder()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFolderAsync() is not { } picked) return;
        var key = CodeSessionRows.FolderKey(picked.Path);
        if (AddedFolders.Prepend(MainFolder).Any(folder => string.Equals(CodeSessionRows.FolderKey(folder), key, StringComparison.OrdinalIgnoreCase))) return;
        SetAddedFolders([.. AddedFolders, picked.Path]);
    }

    /// <summary>Changes the open session's folders, and remembers them as what the project's next session starts with.</summary>
    private void SetAddedFolders(IReadOnlyList<string> folders)
    {
        codeProblem.Visibility = Visibility.Collapsed;
        if (OpenSessionView is { } open) board?.SetExtraFolders(open.Id, folders);
        layout.SetExtraFoldersOf(MainFolder, folders);
        save();
        PaintExtraFolders();
    }
}
