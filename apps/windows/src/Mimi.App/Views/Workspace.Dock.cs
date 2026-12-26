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
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// The dock's menus and small helpers, like opencode's: "Open in" (File Explorer, PowerShell, Windows Terminal), the opened file's
/// "…" menu, the Changes tab's list of changed files by folder, and the right-click menu of a tab. (The browser's menu and hint are in Workspace.Browser.cs.)
/// </summary>
internal sealed partial class Workspace
{
    private readonly List<ChangedFile> changedFiles = [];
    private readonly TextBlock changesAdded = new() { FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock changesRemoved = new() { FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), VerticalAlignment = VerticalAlignment.Center };

    private static void Launch(string program, string arguments, string? folder = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true, WorkingDirectory = folder ?? "" });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // A program that is not installed (Windows Terminal) simply does nothing.
        }
    }

    private static void CopyText(string text)
    {
        if (text.Length == 0) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private MenuFlyoutItem MenuEntry(string text, string id, Action act, string? glyph = null)
    {
        var item = new MenuFlyoutItem { Text = text, Foreground = Theme.Brush("Ink") };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => act();
        return item;
    }

    /// <summary>The programs the folder (or a file's folder) opens in.</summary>
    private void AddOpenIn(IList<MenuFlyoutItemBase> items, string idPrefix, Func<string> folder)
    {
        items.Add(MenuEntry(Loc.T("workspace.menu_open_explorer"), $"{idPrefix}-explorer", () => Launch("explorer.exe", $"\"{folder()}\""), ""));
        items.Add(MenuEntry(Loc.T("workspace.open_powershell"), $"{idPrefix}-powershell", () => Launch("powershell.exe", "", folder()), ""));
        items.Add(MenuEntry(Loc.T("workspace.open_terminal"), $"{idPrefix}-terminal", () => Launch("wt.exe", $"-d \"{folder()}\""), ""));
    }

    private MenuFlyout OpenInMenu()
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        AddOpenIn(menu.Items, "WorkspaceOpenIn", () => root);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuEntry(Loc.T("workspace.copy_path"), "WorkspaceOpenIn-copy", () => CopyText(root), ""));
        return menu;
    }

    private static Button IconButton(string glyph, string id, string tip)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.Brush("Muted") },
            Width = 32,
            Height = 30,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, tip);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    /// <summary>The Files pane's "Open in" button: the folder in File Explorer, PowerShell or Windows Terminal, or its path copied.</summary>
    private Button OpenInButton()
    {
        var button = IconButton("", "WorkspaceOpenIn", Loc.T("workspace.open_in_tip"));
        button.Flyout = OpenInMenu();
        return button;
    }

    /// <summary>The "…" of the opened file: a copy saved elsewhere, its place in File Explorer, its path, and "Open in".</summary>
    private Button FileMenuButton()
    {
        var button = IconButton("", "WorkspaceFileMenu", Loc.T("workspace.file_menu"));
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var file = openFile;
            var has = file is not null && File.Exists(file);
            var save = MenuEntry(Loc.T("workspace.save_copy"), "WorkspaceFileMenu-copy", () => _ = SaveCopy(), "");
            var show = MenuEntry(Loc.T("workspace.show_in_explorer"), "WorkspaceFileMenu-show", () => Launch("explorer.exe", $"/select,\"{file}\""), "");
            var path = MenuEntry(Loc.T("workspace.copy_path"), "WorkspaceFileMenu-path", () => CopyText(file ?? ""), "");
            foreach (var item in new[] { save, show, path }) item.IsEnabled = has;
            menu.Items.Add(save);
            menu.Items.Add(show);
            menu.Items.Add(path);
            var openIn = new MenuFlyoutSubItem { Text = Loc.T("workspace.menu_open_in"), Foreground = Theme.Brush("Ink"), IsEnabled = has };
            AutomationProperties.SetAutomationId(openIn, "WorkspaceFileMenu-open-in");
            AddOpenIn(openIn.Items, "WorkspaceFileMenu-in", () => file is null ? root : System.IO.Path.GetDirectoryName(file) ?? root);
            menu.Items.Add(openIn);
        };
        button.Flyout = menu;
        return button;
    }

    private async Task SaveCopy()
    {
        if (openFile is null || !File.Exists(openFile)) return;
        var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(openFile) };
        var extension = System.IO.Path.GetExtension(openFile);
        picker.FileTypeChoices.Add(extension.Length > 0 ? extension.TrimStart('.').ToUpperInvariant() : Loc.T("common.file"), [extension.Length > 0 ? extension : "."]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var target = await picker.PickSaveFileAsync();
        if (target is not null) File.Copy(openFile, target.Path, overwrite: true);
    }

    // ---------- the changed files ----------

    private static Brush StateBrush(string state) => Theme.Brush(state switch { "A" or "U" => "Ok", "D" => "Bad", "R" => "Muted", _ => "Warn" });

    /// <summary>The Changes tab's top: the source of the changes (git, or the latest turn of a session) and the lines added and removed.</summary>
    private FrameworkElement ChangesHeader()
    {
        var label = new TextBlock { Text = Loc.T("workspace.changes_source_git"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center };
        var source = Picker(label, "WorkspaceChangesSource", Loc.T("workspace.changes_source_git"));
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        var git = MenuEntry(Loc.T("workspace.changes_source_git"), "WorkspaceChangesSource-git", () => ShowChangesOf(turn: false), "");
        var turn = MenuEntry(Loc.T("workspace.changes_source_turn"), "WorkspaceChangesSource-turn", () =>
        {
            if (code?.Timeline is null) _ = NeedsSession(Loc.T("workspace.changes_source_turn"));
            else ShowChangesOf(turn: true);
        });
        turn.Icon = new FontIcon { Glyph = "" };
        menu.Items.Add(git);
        menu.Items.Add(turn);
        source.Flyout = menu;
        changesSource = label;
        changesAdded.Foreground = Theme.Brush("Ok");
        changesRemoved.Foreground = Theme.Brush("Bad");
        var sums = Ui.Row(8, changesAdded, changesRemoved);
        sums.HorizontalAlignment = HorizontalAlignment.Right;
        var grid = new Grid { Padding = new Thickness(8, 6, 12, 6), ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(sums, 1);
        grid.Children.Add(source);
        grid.Children.Add(sums);
        return grid;
    }

    /// <summary>The Changes tab lists what the open session's latest turn wrote, instead of git.</summary>
    private bool changesOfTurn;
    private TextBlock? changesSource;

    private void ShowChangesOf(bool turn)
    {
        changesOfTurn = turn;
        if (changesSource is not null) changesSource.Text = Loc.T(turn ? "workspace.changes_source_turn" : "workspace.changes_source_git");
        _ = RefreshChanges();
    }

    private void FillTurnChanges()
    {
        changesList.Children.Clear();
        changedFiles.Clear();
        diffText.Visibility = Visibility.Collapsed;
        var files = TurnChanges.Of(code?.Timeline?.Lines() ?? []);
        var added = files.Sum(file => file.Added);
        var removed = files.Sum(file => file.Removed);
        changesAdded.Text = added > 0 ? $"+{added}" : "";
        changesRemoved.Text = removed > 0 ? $"-{removed}" : "";
        changesStatus.Text = files.Count == 0 ? Loc.T("workspace.changes_turn_empty") : Loc.T("turns.changed_files", ("n", files.Count));
        foreach (var file in files)
        {
            var name = new TextBlock { Text = file.Path, FontSize = 13, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis };
            var line = new Grid { Padding = new Thickness(10, 4, 12, 4), ColumnSpacing = 8, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var counts = CountsView(new FileCounts(file.Added, file.Removed));
            Grid.SetColumn(counts, 1);
            line.Children.Add(name);
            line.Children.Add(counts);
            AutomationProperties.SetAutomationId(line, $"WorkspaceTurnChanged-{file.Path}");
            AutomationProperties.SetName(line, file.Path);
            line.Tapped += (_, _) =>
            {
                diffText.Text = file.Text;
                diffText.Visibility = Visibility.Visible;
            };
            changesList.Children.Add(line);
        }
    }

    private void FillChangedFiles()
    {
        changesList.Children.Clear();
        foreach (var row in GitChanges.Rows(changedFiles))
        {
            var line = new Grid { Padding = new Thickness(10 + row.Depth * 16, 4, 12, 4), ColumnSpacing = 8, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new FontIcon { Glyph = row.File is null ? "" : "", FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = row.Name, FontSize = 13, Foreground = Theme.Brush(row.File is null ? "Muted" : "Ink"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            line.Children.Add(icon);
            line.Children.Add(name);
            if (row.File is { } file)
            {
                var state = new TextBlock { Text = file.State, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = StateBrush(file.State), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(state, 3);
                line.Children.Add(state);
                if (fileCounts.TryGetValue(file.Path, out var counted))
                {
                    var counts = CountsView(counted);
                    Grid.SetColumn(counts, 2);
                    line.Children.Add(counts);
                }
                AutomationProperties.SetAutomationId(line, $"WorkspaceChanged-{file.Path}");
                AutomationProperties.SetName(line, $"{file.State} {file.Path}");
                line.Tapped += (_, _) => ShowFileDiff(file);
            }
            changesList.Children.Add(line);
        }
    }

    private Dictionary<string, FileCounts> fileCounts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fills the per-file numbers of the git list and returns their sum. New files are not in git's diff, so their lines are counted here.</summary>
    private (int Added, int Removed) CountFiles(string numstatZ)
    {
        fileCounts = new(GitChanges.PerFile(numstatZ), StringComparer.OrdinalIgnoreCase);
        foreach (var file in changedFiles.Where(file => file.State == "U" && !fileCounts.ContainsKey(file.Path)))
        {
            if (GitChanges.NewFile(System.IO.Path.Combine(root, file.Path)) is { } counted) fileCounts[file.Path] = counted;
        }
        return (fileCounts.Values.Sum(counts => counts.Added ?? 0), fileCounts.Values.Sum(counts => counts.Removed ?? 0));
    }

    /// <summary>"+3 -1" as git counts, or the word for a binary file.</summary>
    private static StackPanel CountsView(FileCounts counts)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (counts.Added is null) panel.Children.Add(new TextBlock { Text = Loc.T("turns.binary"), FontSize = 12, Foreground = Theme.Brush("Muted") });
        else
        {
            panel.Children.Add(new TextBlock { Text = $"+{counts.Added}", FontSize = 12, Foreground = StateBrush("A") });
            panel.Children.Add(new TextBlock { Text = $"-{counts.Removed}", FontSize = 12, Foreground = StateBrush("D") });
        }
        return panel;
    }

    /// <summary>The diff of one changed file (a file git does not track yet shows its first lines instead).</summary>
    private async void ShowFileDiff(ChangedFile file)
    {
        var folder = root;
        try
        {
            var text = file.State == "U"
                ? string.Join("\n", File.ReadLines(System.IO.Path.Combine(root, file.Path)).Take(200))
                : (await Git("diff", "HEAD", "--", file.Path)).Output;
            if (folder != root) return;
            diffText.Text = text.Length > 30000 ? text[..30000] + "\n…" : text.TrimEnd();
            diffText.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            // Nobody waits for this method: an error that got out would end the app.
            changesStatus.Text = error.Message;
        }
    }

    // ---------- a tab's right-click menu ----------

    private MenuFlyout TabMenu(string id)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)) };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var at = layout.OpenTabs.IndexOf(id);
            var close = MenuEntry(Loc.T("workspace.close_tab"), $"WorkspaceTabMenuClose-{id}", () => CloseTab(id));
            close.IsEnabled = layout.OpenTabs.Count > 1;
            var others = MenuEntry(Loc.T("workspace.tab_close_others"), $"WorkspaceTabMenuOthers-{id}", () => CloseTabs(layout.OpenTabs.Where(tab => tab != id)));
            others.IsEnabled = layout.OpenTabs.Count > 1;
            var right = MenuEntry(Loc.T("workspace.tab_close_right"), $"WorkspaceTabMenuRight-{id}", () => CloseTabs(layout.OpenTabs.Skip(at + 1)));
            right.IsEnabled = at >= 0 && at < layout.OpenTabs.Count - 1;
            menu.Items.Add(close);
            menu.Items.Add(others);
            menu.Items.Add(right);
        };
        return menu;
    }

    private void CloseTabs(IEnumerable<string> ids)
    {
        foreach (var tab in ids.ToList()) CloseTab(tab);
    }
}
