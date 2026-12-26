using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Web.WebView2.Core;
using Mimi.App.Controls;
using Mimi.App.Native;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Mimi.App.Views;

/// <summary>
/// Mimi Workspace (packages/desktop/workspace.*): a window of its own with the files of a folder (tree + a
/// text editor), a browser (a Firefox window of Mimi's own profile, with drawing on a picture of it) and a terminal (ConPTY + xterm.js).
/// Three zones, sessions | chat | dock: the two outer ones open and close and have a bar to drag; the dock shows one
/// tab at a time (Changes, Browser, Files, Terminal, then three empty ones). Everything stays on this computer; the
/// folder and the layout are remembered in config.json.
/// </summary>
internal sealed partial class Workspace : Window
{
    private const int MaxFile = 1_500_000;
    private const int MaxEntries = 2000;
    private readonly AppConfig config;
    private readonly Action save;
    private readonly TextBlock rootText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock chatFolder = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TreeView tree = new() { SelectionMode = TreeViewSelectionMode.None, CanDragItems = false, CanReorderItems = false };
    private readonly TextBox filter = new() { PlaceholderText = Loc.T("workspace.filter_file_names"), FontSize = 12, MinWidth = 90 };
    private readonly TextBlock fileName = new() { Text = Loc.T("workspace.the_opened_file_appears_here"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox editor = new() { FlowDirection = FlowDirection.LeftToRight, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, IsSpellCheckEnabled = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock saved = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private FrameworkElement[] fileActions = [];
    private readonly AutoSuggestBox url = new() { FlowDirection = FlowDirection.LeftToRight, PlaceholderText = Loc.T("workspace.type_a_url_or_search_words"), VerticalAlignment = VerticalAlignment.Center, TextMemberPath = nameof(AddressSuggestion.Url) };
    private readonly Grid browserView = new();
    private readonly TextBlock externalStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("Muted") };
    private readonly Func<string>? browserProfile;
    private readonly WebView2 terminal = new() { FlowDirection = FlowDirection.LeftToRight };
    private bool terminalStarted;
    private readonly TextBlock termStatus = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock changesStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 0), Foreground = Theme.Brush("Muted") };
    private readonly StackPanel changesList = new() { Spacing = 2 };
    private readonly TextBox diffText = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11,
        MaxHeight = 320, Visibility = Visibility.Collapsed,
    };
    private Border? terminalPane;
    private Border? changesPane;
    // ---- the three zones: sessions | chat | dock (Mimi.Core WorkspaceLayout does the arithmetic) ----
    private readonly WorkspaceLayoutState layout;
    /// <summary>The zone the person opened last: the first to give way when the window is too narrow for both.</summary>
    private WorkspaceSide lastOpened = WorkspaceSide.Right;
    /// <summary>The dock is really on screen: open and not squeezed out by a narrow window.</summary>
    private bool rightZoneShown = true;
    private double bodyWidth;
    private readonly ColumnDefinition sessionsColumn = new(), sessionsBarColumn = new(), chatColumn = new() { Width = new GridLength(1, GridUnitType.Star) }, dockBarColumn = new(), dockColumn = new();
    private FrameworkElement? sessionsZone, dockZone;
    private PaneSplitter? sessionsBar, dockBar;
    private Button? sessionsToggle, dockToggle;
    /// <summary>Transparent cover over every zone while a bar is dragged, so no web page under the pointer takes the drag.</summary>
    private readonly Grid shield = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, FrameworkElement> dockPanes = [];
    private readonly Dictionary<string, ToggleButton> dockTabs = [];
    private readonly Dictionary<string, Button> dockTabClose = [];
    private StackPanel? tabStrip;
    private Button? addTab;
    private MenuFlyout? addMenu;
    private Button? moreTabs;
    private Flyout? moreFlyout;
    private StackPanel? morePanel;
    private List<string> hiddenTabs = [];
    private bool fitPending;
    private double dockWidth;
    private readonly TextBlock changesBadge = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Grid annotate = new() { Visibility = Visibility.Collapsed };
    private readonly Image shot = new() { Stretch = Stretch.Uniform };
    private readonly Canvas ink = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Grid picture = new();
    private bool crlf;
    private string root = "";
    private string? openFile;
    private ConPty? shell;
    private (int Cols, int Rows) size = (100, 30);
    private Polyline? stroke;
    private Windows.UI.Color pen = Windows.UI.Color.FromArgb(255, 240, 70, 110);

    private readonly Func<byte[], string, Task<bool>>? sendToChat;
    private readonly Action? showSettings;
    private readonly TurnUndoClient? turnUndo;

    public Workspace(AppConfig config, Action save, Func<byte[], string, Task<bool>>? sendToChat = null, Func<string>? browserProfile = null, Lookups? lookups = null, Action<string>? showHub = null, CodeSessionBoard? board = null, CodeChat? code = null, Action? showSettings = null, TurnUndoClient? turnUndo = null)
    {
        this.turnUndo = turnUndo;
        WatchTurns();
        this.showSettings = showSettings;
        this.lookups = lookups;
        this.board = board;
        this.code = code;
        this.config = config;

        this.save = save;
        layout = config.WorkspaceLayout;
        rightZoneShown = layout.RightVisible;
        if (code is not null)
        {
            code.Style = layout.OutputStyle;
            // The same list the extensions menu switches, so a change counts from the next message.
            code.Off = layout.OffExtensions;
        }
        this.sendToChat = sendToChat;
        this.browserProfile = browserProfile;
        this.showHub = showHub;
        Title = "Mimi Workspace";
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Mimi.ico"));
        var area = DisplayArea.Primary.WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min(1380, area.Width - 40), Math.Min(860, area.Height - 40)));

        var top = new Grid { Padding = new Thickness(12, 8, 12, 8), ColumnSpacing = 10, Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) top.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        // In a right-to-left window the sessions zone is on the right, so its button wears the other half-filled square.
        sessionsToggle = Ui.IconButton(Loc.IsRightToLeft ? Ui.GlyphDockRight : Ui.GlyphDockLeft, () => ToggleZone(WorkspaceSide.Left), Loc.T("workspace.toggle_sessions"), id: "WorkspaceToggleSessions", size: 34);
        dockToggle = Ui.IconButton(Loc.IsRightToLeft ? Ui.GlyphDockLeft : Ui.GlyphDockRight, () => ToggleZone(WorkspaceSide.Right), Loc.T("workspace.toggle_dock"), id: "WorkspaceToggleDock", size: 34);
        var shortcuts = Ui.IconButton("\uE765", OpenShortcuts, Loc.T("shortcuts.title"), tip: Loc.T("shortcuts.title") + " (Ctrl+/)", id: "WorkspaceShortcuts", size: 34);
        var brand = Ui.Row(8, new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = Theme.Brush("Accent"),
            Child = new TextBlock { Text = "M", Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        }, new TextBlock { Text = "Mimi Workspace", FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center });
        var choose = Ui.Button(Loc.T("workspace.choose_folder"), () => _ = ChooseRoot(), "ghost", "WorkspaceRoot");
        var changesToggle = Ui.Button(Loc.T("workspace.changes"), () => SelectTab(DockTabs.Changes), "ghost", "WorkspaceChanges");
        rootText.Foreground = Theme.Brush("Muted");
        var home = Ui.Button(Loc.T("workspace.home"), GoHome, "ghost", "WorkspaceHome");
        UIElement[] bar = [sessionsToggle, brand, home, choose, changesToggle, rootText, shortcuts, dockToggle];
        for (var i = 0; i < bar.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)bar[i], i);
            top.Children.Add(bar[i]);
        }

        var body = BuildBody();
        zonesBody = body;

        var page = new Grid { Background = Theme.Brush("Bg") };
        // The Mimi brushes recolour by themselves; Fluent's own text, boxes and menus need to be told, now and at every switch.
        void FollowTheme()
        {
            page.RequestedTheme = Theme.Element;
            AppWindow.TitleBar.PreferredTheme = Theme.Current == "light" ? TitleBarTheme.Light : TitleBarTheme.Dark;
        }
        FollowTheme();
        Theme.Changed += FollowTheme;
        Closed += (_, _) => Theme.Changed -= FollowTheme;
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        page.Children.Add(top);
        page.Children.Add(body);
        var homePage = BuildHome();
        Grid.SetRow(homePage, 1);
        page.Children.Add(homePage);
        page.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden; // or "Ctrl+S" floats over the whole window
        page.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.S, () => _ = SaveFile()));
        page.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.O, () => _ = ChooseRoot()));
        page.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.B, () => ToggleZone(WorkspaceSide.Left)));
        page.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.B, () => ToggleZone(WorkspaceSide.Right), Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift));
        // This window is its own Window, so the main window's Ctrl+/ and F1 do not reach it: it adds its own.
        page.KeyboardAccelerators.Add(Accelerator((Windows.System.VirtualKey)191, OpenShortcuts));
        page.KeyboardAccelerators.Add(Accelerator(Windows.System.VirtualKey.F1, OpenShortcuts, Windows.System.VirtualKeyModifiers.None));
        for (var i = 0; i < DockTabs.All.Count; i++)
        {
            var id = DockTabs.All[i];
            page.KeyboardAccelerators.Add(Accelerator((Windows.System.VirtualKey)((int)Windows.System.VirtualKey.Number1 + i), () => SelectTab(id)));
        }
        // The ContentControl is only for the font: plain text inherits it from here (App.xaml, MimiFont).
        Content = new ContentControl
        {
            Content = page,
            FontFamily = (FontFamily)Application.Current.Resources["MimiFont"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = false,
        };
        LayoutDirection.Follow(this, page);
        Closed += (_, _) =>
        {
            StopTurnClock();
            shell?.Dispose();
            shell = null;
            CloseTerminal();
            StopWatching();
        };
        root = Directory.Exists(config.WorkspaceRoot) ? config.WorkspaceRoot : config.PcAgent.Folders.FirstOrDefault(Directory.Exists) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        ShowRoot();
        PaintComposer();
        // The lists (models, skills, MCP servers) are asked when a connection comes up; this window may open long after.
        lookups?.Refresh();
        // WP4: the terminal's WebView2 is created when its tab is opened (ShowTab), not with the
        // window — opening Workspace used to cost ~140 MB of WebView2 before anyone asked for it.
        ShowTab(layout.DockTab);
        _ = RefreshChangesBadge();
        ConnectSessions();
    }

    private static KeyboardAccelerator Accelerator(Windows.System.VirtualKey key, Action act, Windows.System.VirtualKeyModifiers modifiers = Windows.System.VirtualKeyModifiers.Control)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            act();
        };
        return accelerator;
    }

    /// <summary>The shortcut list, from Ctrl+/, F1 or the top bar's keyboard button.</summary>
    private void OpenShortcuts() => _ = ShortcutDialog.ShowAsync(Content.XamlRoot, Mimi.Core.ViewModels.ChatViewModel.SwapsKeys(App.Instance?.Session?.UiValue("mimi.ctrlEnterQueue")));

    private static Border Pane(string title, UIElement? actions, UIElement body, string id)
    {
        var head = new Grid { Padding = new Thickness(10, 6, 8, 6), ColumnSpacing = 6, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(new TextBlock { Text = title, FontSize = 11, CharacterSpacing = 60, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        if (actions is FrameworkElement element)
        {
            element.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(element, 1);
            head.Children.Add(element);
        }
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow((FrameworkElement)body, 1);
        grid.Children.Add(head);
        grid.Children.Add(body);
        var pane = new Border { Child = grid, Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0) };
        AutomationProperties.SetAutomationId(pane, id);
        return pane;
    }

    // ---------- files ----------

    private Border FilesPane()
    {
        var refresh = Ui.IconButton(Ui.GlyphRefresh, ShowRoot, Loc.T("common.reload"), size: 32);
        filter.TextChanged += (_, _) => ShowRoot();
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // A folder or file icon beside the name, drawn by the icon font (a glyph inside the text showed as an empty box).
        tree.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<TreeViewItem ItemsSource='{Binding Children}' Tag='{Binding Content}' AutomationProperties.Name='{Binding Content.Label}'>" +
            "<StackPanel Orientation='Horizontal' Spacing='8'>" +
            "<FontIcon FontSize='14' Glyph='{Binding Content.Glyph}'/><TextBlock Text='{Binding Content.Label}'/>" +
            "</StackPanel></TreeViewItem></DataTemplate>");
        // Right-click (or the menu key) on a file or folder: the same actions as the "…" of an open file.
        tree.ContextRequested += (_, args) =>
        {
            var at = args.OriginalSource as DependencyObject;
            while (at is not null and not TreeViewItem) at = VisualTreeHelper.GetParent(at);
            if (at is not TreeViewItem item || (tree.NodeFromContainer(item)?.Content ?? item.Tag) is not Entry entry) return;
            args.Handled = true;
            var menu = EntryMenu(entry);
            if (args.TryGetPosition(item, out var point)) menu.ShowAt(item, point);
            else menu.ShowAt(item);
        };
        tree.Expanding += (_, args) => Fill(args.Node);
        tree.ItemInvoked += (sender, args) =>
        {
            if (args.InvokedItem is TreeViewNode { Content: Entry entry } node)
            {
                if (entry.Dir) node.IsExpanded = !node.IsExpanded;
                else _ = OpenFile(entry.Path);
            }
        };
        AutomationProperties.SetAutomationId(tree, "WorkspaceTree");
        body.Children.Add(tree);
        var head = new Grid { Padding = new Thickness(10, 6, 8, 6), ColumnSpacing = 6, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(fileName);
        // Saving and closing are offered once there is a file to save or close.
        fileActions = [Ui.Button(Loc.T("common.save"), () => _ = SaveFile(), "pri", "WorkspaceSave", Loc.T("workspace.save_ctrl_s")), Ui.IconButton(Ui.GlyphCancel, CloseFile, Loc.T("workspace.close_file"), size: 32)];
        foreach (var action in fileActions) action.Visibility = Visibility.Collapsed;
        viewButton = Ui.Button(Loc.T("workspace.view_page"), () => { if (openFile is not null) ViewPage(openFile); }, "", "WorkspaceViewPage", Loc.T("workspace.view_page_tip"));
        showButton = Ui.IconButton("\uE838", () => Launch("explorer.exe", $"/select,\"{openFile}\""), Loc.T("workspace.show_in_explorer"), id: "WorkspaceShowFile", size: 32);
        viewButton.Visibility = showButton.Visibility = Visibility.Collapsed;
        var actions = Ui.Row(4, saved, viewButton, fileActions[0], showButton, fileActions[1], FileMenuButton());
        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        var preview = new Grid();
        preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        editor.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(editor, Loc.T("workspace.file_content"));
        editor.TextChanged += (_, _) =>
        {
            // Opening or closing a file changes the box too: only words that differ from the file are an edit.
            if (openFile is null || Lines(editor.Text) == loaded)
            {
                if (saved.Text == Loc.T("workspace.edited")) saved.Text = "";
                return;
            }
            saved.Text = Loc.T("workspace.edited");
            saved.Foreground = Theme.Brush("Warn");
        };
        Grid.SetRow(editor, 1);
        preview.Children.Add(head);
        preview.Children.Add(editor);
        Grid.SetRow(preview, 1);
        body.Children.Add(preview);
        var files = Pane(TabLabel(DockTabs.Files).ToUpperInvariant(), Ui.Row(4, filter, refresh, OpenInButton()), body, "WorkspaceFiles");
        DragFiles(files);
        return files;
    }

    private MenuFlyout EntryMenu(Entry entry)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)) };
        if (!entry.Dir)
        {
            menu.Items.Add(MenuEntry(Loc.T("common.open"), "WorkspaceTreeMenu-open", () => _ = OpenFile(entry.Path)));
            if (IsPage(entry.Path)) menu.Items.Add(MenuEntry(Loc.T("workspace.view_page"), "WorkspaceTreeMenu-view", () => ViewPage(entry.Path)));
        }
        menu.Items.Add(MenuEntry(Loc.T("workspace.show_in_explorer"), "WorkspaceTreeMenu-show", () => Launch("explorer.exe", $"/select,\"{entry.Path}\"")));
        menu.Items.Add(MenuEntry(Loc.T("workspace.copy_path"), "WorkspaceTreeMenu-path", () => CopyText(entry.Path)));
        return menu;
    }

    private sealed record Entry(string Name, string Path, bool Dir, long Size)
    {
        public string Glyph => Dir ? "\uE8B7" : "\uE8A5";
        public string Label => Dir ? Name : $"{Name}   {(Size >= 1024 ? $"{Size / 1024} KB" : $"{Size} B")}";
        public override string ToString() => Label;
    }

    /// <summary>A path inside the chosen folder, or an error (the workspace never reaches outside it).</summary>
    private string Inside(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var top = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        if (!string.Equals(full, top, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(top + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(Loc.T("workspace.this_file_is_outside_the_workspace"));
        }
        return full;
    }

    private void ShowRoot()
    {
        rootText.Text = root;
        ToolTipService.SetToolTip(rootText, root);
        chatFolder.Text = System.IO.Path.GetFileName(root.TrimEnd('\\')) is { Length: > 0 } folderName ? folderName : root;
        tree.RootNodes.Clear();
        var top = new TreeViewNode { Content = new Entry(System.IO.Path.GetFileName(root.TrimEnd('\\')) is { Length: > 0 } name ? name : root, root, true, 0), HasUnrealizedChildren = true };
        tree.RootNodes.Add(top);
        Fill(top);
        top.IsExpanded = true;
        // A new root is a new folder to watch; the same root (a filter change redraws the tree) keeps its watcher.
        WatchRoot();
    }

    private void Fill(TreeViewNode node)
    {
        if (node.Content is not Entry { Dir: true } entry || !node.HasUnrealizedChildren && node.Children.Count > 0) return;
        node.Children.Clear();
        node.HasUnrealizedChildren = false;
        try
        {
            foreach (var item in ReadEntries(entry.Path)) node.Children.Add(new TreeViewNode { Content = item, HasUnrealizedChildren = item.Dir });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            node.Children.Add(new TreeViewNode { Content = new Entry(Loc.T("workspace.cannot_read", ("message", error.Message)), entry.Path, false, 0) });
        }
    }

    /// <summary>
    /// A folder's children as the tree shows them (Fill and the watcher both use this): hidden and .git entries
    /// left out, the name filter applied, folders first and then by name.
    /// </summary>
    private List<Entry> ReadEntries(string path)
    {
        var word = filter.Text.Trim();
        return new DirectoryInfo(Inside(path)).EnumerateFileSystemInfos()
            .Where(info => info.Name != ".git" && (info.Attributes & FileAttributes.Hidden) == 0)
            .Take(MaxEntries)
            .Select(info => new Entry(info.Name, info.FullName, info is DirectoryInfo, info is FileInfo file ? file.Length : 0))
            .Where(item => item.Dir || word.Length == 0 || item.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Dir ? 0 : 1).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async Task ChooseRoot()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        SwitchRoot(folder.Path);
    }

    /// <summary>The Workspace works in another folder: its files, its changes, its terminal and the composer's project follow.</summary>
    private void SwitchRoot(string folder)
    {
        if (!Directory.Exists(folder)) return;
        root = folder;
        config.WorkspaceRoot = root;
        RecentList.Touch(layout.RecentFolders, root, RecentList.MaxFolders);
        save();
        CloseFile();
        ShowRoot();
        PaintComposer();
        _ = RefreshChangesBadge();
        homeProject = null;
        FillHome();
        // The terminal starts again in the new folder.
        shell?.Dispose();
        shell = null;
        // Before the terminal's page is up there is nowhere to show a shell's first words: it starts one when it is ready.
        if (terminalReady) StartShell();
    }

    private bool terminalReady;

    private async Task OpenFile(string path)
    {
        try
        {
            var file = new FileInfo(Inside(path));
            if (file.Length > MaxFile) throw new IOException(Loc.T("workspace.the_file_is_too_large_to", ("size", file.Length / 1024)));
            var bytes = await File.ReadAllBytesAsync(file.FullName);
            if (bytes.AsSpan(0, Math.Min(8000, bytes.Length)).Contains((byte)0)) throw new IOException(Loc.T("workspace.this_looks_like_a_binary_file"));
            openFile = file.FullName;
            fileName.Text = System.IO.Path.GetRelativePath(root, file.FullName);
            var content = System.Text.Encoding.UTF8.GetString(bytes);
            crlf = content.Contains("\r\n");
            loaded = Lines(content);
            viewButton!.Visibility = IsPage(file.FullName) ? Visibility.Visible : Visibility.Collapsed;
            editor.Text = content;
            editor.Visibility = Visibility.Visible;
            foreach (var action in fileActions) action.Visibility = Visibility.Visible;
            showButton!.Visibility = Visibility.Visible;
            saved.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            fileName.Text = Loc.T("workspace.could_not_open", ("message", error.Message));
        }
    }

    /// <summary>What the opened file holds, to tell an edit from a file that was only opened.</summary>
    private string loaded = "";
    private Button? viewButton, showButton;

    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>A file the Browser tab shows as a page (a game or a site the agent made).</summary>
    private static bool IsPage(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm" or ".svg";

    /// <summary>Shows a page from the disk in the Browser tab.</summary>
    private void ViewPage(string path)
    {
        SelectTab(DockTabs.Browser);
        url.Text = new Uri(path).AbsoluteUri;
        Go();
    }

    private async Task SaveFile()
    {
        if (openFile is null) return;
        try
        {
            // The editor ends lines with \r; the file keeps the line ends it had.
            var text = Lines(editor.Text);
            await File.WriteAllTextAsync(Inside(openFile), crlf ? text.Replace("\n", "\r\n") : text);
            loaded = text;
            saved.Text = Loc.T("common.saved");
            saved.Foreground = Theme.Brush("Ok");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            saved.Text = Loc.T("common.could_not_save", ("refused", error.Message));
            saved.Foreground = Theme.Brush("Bad");
        }
    }

    private void CloseFile()
    {
        openFile = null;
        loaded = "";
        viewButton!.Visibility = showButton!.Visibility = Visibility.Collapsed;
        editor.Text = "";
        editor.Visibility = Visibility.Collapsed;
        foreach (var action in fileActions) action.Visibility = Visibility.Collapsed;
        fileName.Text = Loc.T("workspace.the_opened_file_appears_here");
        saved.Text = "";
    }

    // ---------- changed files (like opencode's changed-files review) ----------

    // ---------- the zones and the dock ----------

    /// <summary>Sessions (left) | chat (middle, cannot be closed) | dock (right, one tab at a time).</summary>
    private Grid BuildBody()
    {
        var body = new Grid { ColumnSpacing = 0 };
        foreach (var column in new[] { sessionsColumn, sessionsBarColumn, chatColumn, dockBarColumn, dockColumn }) body.ColumnDefinitions.Add(column);
        sessionsZone = BuildSessionsZone();
        var chat = ChatZone();
        DropOnChat(chat);
        dockZone = BuildDock();
        sessionsBar = new PaneSplitter(Loc.T("workspace.resize_sessions"), "WorkspaceSessionsBar");
        dockBar = new PaneSplitter(Loc.T("workspace.resize_dock"), "WorkspaceDockBar");
        WireBar(sessionsBar, WorkspaceSide.Left);
        WireBar(dockBar, WorkspaceSide.Right);
        UIElement[] zones = [sessionsZone, sessionsBar, chat, dockBar, dockZone];
        for (var i = 0; i < zones.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)zones[i], i);
            body.Children.Add(zones[i]);
        }
        Grid.SetColumnSpan(shield, zones.Length);
        body.Children.Add(shield);
        body.SizeChanged += (_, e) =>
        {
            bodyWidth = e.NewSize.Width;
            ApplyLayout();
        };
        return body;
    }

    /// <summary>
    /// The middle zone: a header like Claude Code's (folder / session title, then a "…" button with the session's menu)
    /// over the chat, which is still a placeholder. There is no session yet, so the menu items that act on one are
    /// shown but off; "Open in" works on the folder.
    /// </summary>
    private Border ChatZone()
    {
        var more = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 14 },
            Width = 30,
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Theme.Brush("Muted"),
            Flyout = ChatMenu(),
        };
        AutomationProperties.SetAutomationId(more, "WorkspaceChatMenu");
        AutomationProperties.SetName(more, Loc.T("workspace.chat_menu"));
        ToolTipService.SetToolTip(more, Loc.T("workspace.chat_menu"));
        chatFolder.Foreground = Theme.Brush("Ink");
        var title = chatTitle;
        title.Text = Loc.T("workspace.session_untitled");
        title.Foreground = Theme.Brush("Ink");
        AutomationProperties.SetAutomationId(title, "WorkspaceChatTitle");
        var slash = new TextBlock { Text = "/", FontSize = 13, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
        var head = new Grid { Padding = new Thickness(14, 6, 8, 6), ColumnSpacing = 8, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var folderIcon = new FontIcon { Glyph = "", FontSize = 14, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, MaxWidth = 220, Children = { folderIcon, chatFolder } };
        head.Children.Add(folderRow);
        Grid.SetColumn(slash, 1);
        head.Children.Add(slash);
        Grid.SetColumn(title, 2);
        head.Children.Add(title);
        var usage = UsageChip();
        Grid.SetColumn(usage, 3);
        head.Children.Add(usage);
        Grid.SetColumn(more, 4);
        head.Children.Add(more);

        codeProblem.Foreground = Theme.Brush("Bad");
        AutomationProperties.SetAutomationId(codeProblem, "WorkspaceCodeProblem");
        var middle = new Grid();
        middle.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        middle.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        middle.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        middle.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var timeline = BuildTimeline();
        Grid.SetRow(timeline, 2);
        Grid.SetRow(todoBox, 3);
        AutomationProperties.SetAutomationId(todoBox, "WorkspaceTodos");
        Grid.SetRow(jobStrip, 1);
        middle.Children.Add(jobStrip);
        middle.Children.Add(codeProblem);
        middle.Children.Add(timeline);
        middle.Children.Add(todoBox);
        Grid.SetRow(middle, 1);
        var composerBlock = ChatComposer();
        composerBlock.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(composerBlock, 2);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(head);
        grid.Children.Add(middle);
        grid.Children.Add(composerBlock);
        var zone = new Border { Child = grid, Background = Theme.Brush("Panel") };
        AutomationProperties.SetAutomationId(zone, "WorkspaceChat");
        AutomationProperties.SetName(zone, Loc.T("workspace.zone_chat"));
        return zone;
    }

    /// <summary>The "…" menu of a session, in the order of the design. It is built when it opens, from the session that is open.</summary>
    private MenuFlyout ChatMenu()
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Opening += (_, _) => FillChatMenu(menu);
        return menu;
    }

    private void FillChatMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var session = OpenSessionView;

        // A choice that acts on the session: it works when one is open, and says so when none is.
        MenuFlyoutItem Item(string text, string id, Action<CodeSessionView>? act, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text, Foreground = Theme.Brush("Ink") };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) =>
            {
                if (act is null) _ = NotBuilt(text);
                else if (OpenSessionView is { } open) act(open);
                else _ = NeedsSession(text);
            };
            return item;
        }

        var openIn = new MenuFlyoutSubItem { Text = Loc.T("workspace.menu_open_in"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(openIn, "WorkspaceChatMenu-open-in");
        var explorer = new MenuFlyoutItem { Text = Loc.T("workspace.menu_open_explorer"), Foreground = Theme.Brush("Ink"), Icon = new FontIcon { Glyph = "" } };
        AutomationProperties.SetAutomationId(explorer, "WorkspaceChatMenu-explorer");
        explorer.Click += (_, _) =>
        {
            // The open session's own folder: it differs from the Workspace's when the person chose not to switch.
            var folder = OpenSessionView?.Folder is { Length: > 0 } own ? own : root;
            if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        };
        openIn.Items.Add(explorer);
        foreach (var id in new[] { DockTabs.Files, DockTabs.Terminal, DockTabs.Browser })
        {
            var tab = new MenuFlyoutItem { Text = TabLabel(id), Icon = new FontIcon { Glyph = TabGlyph(id) }, Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(tab, $"WorkspaceChatMenu-open-{id}");
            tab.Click += (_, _) => SelectTab(id);
            openIn.Items.Add(tab);
        }
        menu.Items.Add(openIn);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Loc.T(session is { Pinned: true } ? "workspace.menu_unpin" : "workspace.menu_pin"), "WorkspaceChatMenu-pin", open => board?.Pin(open.Id, !open.Pinned), "P"));
        menu.Items.Add(Item(Loc.T("workspace.menu_unread"), "WorkspaceChatMenu-unread", open => MarkSessionUnread(open.Id), "U"));
        menu.Items.Add(Item(Loc.T("workspace.menu_rename"), "WorkspaceChatMenu-rename", open => _ = RenameSession(open), "R"));
        menu.Items.Add(Item(Loc.T("workspace.menu_fork"), "WorkspaceChatMenu-fork", ForkSession, "F"));
        menu.Items.Add(Item(Loc.T("workspace.menu_share"), "WorkspaceChatMenu-share", open => _ = ShareTranscript(open)));
        menu.Items.Add(Item(Loc.T("workspace.menu_feedback"), "WorkspaceChatMenu-feedback", _ => SendFeedback()));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(session is null ? Item(Loc.T("workspace.menu_section"), "WorkspaceChatMenu-section", _ => { }) : SectionMenu(session, "WorkspaceChatMenu-section"));
        menu.Items.Add(session is null ? Item(Loc.T("workspace.menu_move_under"), "WorkspaceChatMenu-move", _ => { }) : MoveMenu(session, "WorkspaceChatMenu-move"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TranscriptItem());
        menu.Items.Add(StyleMenu());
        menu.Items.Add(KeepAwakeItem());
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Loc.T(session is { Archived: true } ? "workspace.menu_unarchive" : "workspace.menu_archive"), "WorkspaceChatMenu-archive", open =>
        {
            board?.Archive(open.Id, !open.Archived);
            if (!open.Archived && code?.OpenId == open.Id) code.Close();
            PaintChat();
        }, "A"));
        var delete = Item(Loc.T("workspace.menu_delete"), "WorkspaceChatMenu-delete", open => _ = DeleteSession(open), "D");
        delete.Foreground = Theme.Brush("Bad");
        menu.Items.Add(delete);
    }

    private static Border Placeholder(string title, string hint, string id)
    {
        var text = Ui.Hint(hint, "Faint");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new Thickness(16);
        var pane = Pane(title.ToUpperInvariant(), null, text, id);
        pane.BorderThickness = new Thickness(0);
        return pane;
    }

    private Grid BuildDock()
    {
        var dock = new Grid { Background = Theme.Brush("Panel") };
        dock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        dock.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var files = FilesPane();
        var web = BrowserPane();
        terminalPane = TerminalPane();
        changesPane = ChangesPane();
        dockPanes[DockTabs.Changes] = changesPane;
        dockPanes[DockTabs.Browser] = web;
        dockPanes[DockTabs.Files] = files;
        dockPanes[DockTabs.Terminal] = terminalPane;
        dockPanes[DockTabs.Tasks] = TasksPane();
        dockPanes[DockTabs.Plan] = PlanPane();
        dockPanes[DockTabs.Activity] = ActivityPane();
        dockPanes[DockTabs.Usage] = UsagePane();
        dockPanes[DockTabs.History] = HistoryPane();

        // One line like a browser's: the tabs that are open (icon + name, the chosen one lifted and outlined), then a "+" that
        // opens the others. Closing a tab only takes it out of the strip: what it holds (the shell, the page, unsaved text) stays.
        tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var id in DockTabs.All) dockTabs[id] = MakeTab(id);
        addMenu = new MenuFlyout();
        addMenu.Opening += (_, _) =>
        {
            addMenu.Items.Clear();
            foreach (var id in DockTabs.All.Where(id => !layout.OpenTabs.Contains(id)))
            {
                var item = new MenuFlyoutItem { Text = TabLabel(id), Icon = new FontIcon { Glyph = TabGlyph(id) } };
                item.Click += (_, _) => SelectTab(id);
                addMenu.Items.Add(item);
            }
        };
        addTab = new Button
        {
            Content = new FontIcon { Glyph = "\uE710", FontSize = 13 },
            Width = 32,
            Height = 32,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Flyout = addMenu,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(addTab, "WorkspaceTabAdd");
        AutomationProperties.SetName(addTab, Loc.T("workspace.add_tab"));
        ToolTipService.SetToolTip(addTab, Loc.T("workspace.add_tab"));
        // Tabs that do not fit the width go into a menu behind a chevron (FitTabs); the chosen tab always stays in the strip.
        moreTabs = new Button
        {
            Content = new FontIcon { Glyph = "\uE70D", FontSize = 11 },
            Width = 32,
            Height = 32,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(moreTabs, "WorkspaceTabMore");
        AutomationProperties.SetName(moreTabs, Loc.T("workspace.more_tabs"));
        ToolTipService.SetToolTip(moreTabs, Loc.T("workspace.more_tabs"));
        morePanel = new StackPanel { Spacing = 2, MinWidth = 200 };
        moreFlyout = new Flyout { Content = morePanel, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        moreFlyout.Opening += (_, _) => FillMoreTabs();
        moreFlyout.FlyoutPresenterStyle = PopupStyle(typeof(FlyoutPresenter));
        addMenu.MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter));
        moreTabs.Flyout = moreFlyout;
        var strip = new Grid { ColumnSpacing = 2 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) strip.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        tabStrip.HorizontalAlignment = HorizontalAlignment.Left;
        strip.Children.Add(tabStrip);
        Grid.SetColumn(moreTabs, 1);
        strip.Children.Add(moreTabs);
        Grid.SetColumn(addTab, 2);
        strip.Children.Add(addTab);
        var tabBar = new Border
        {
            Child = strip,
            Padding = new Thickness(6, 4, 6, 4),
            BorderBrush = Theme.Brush("Line"),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        AutomationProperties.SetName(tabBar, Loc.T("workspace.dock_tabs"));
        dock.Children.Add(tabBar);
        // All the panes live in the one cell and are only shown or hidden: a hidden pane keeps its shell, its page and its unsaved text.
        foreach (var pane in dockPanes.Values)
        {
            if (pane is Border border) border.BorderThickness = new Thickness(0);
            pane.Visibility = Visibility.Collapsed;
            Grid.SetRow(pane, 1);
            dock.Children.Add(pane);
        }
        RebuildTabs();
        return dock;
    }

    /// <summary>A popup is not under the window's content, so it takes the window's theme and colours itself.</summary>
    private static Style PopupStyle(Type presenter)
    {
        var style = new Style(presenter);
        style.Setters.Add(new Setter(Control.BackgroundProperty, Theme.Brush("Panel")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.Brush("Line")));
        return style;
    }

    private ToggleButton MakeTab(string id)
    {
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9 },
            Width = 20,
            Height = 20,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(close, $"WorkspaceTabClose-{id}");
        AutomationProperties.SetName(close, Loc.T("workspace.close_tab"));
        ToolTipService.SetToolTip(close, Loc.T("workspace.close_tab"));
        close.Click += (_, _) => CloseTab(id);
        dockTabClose[id] = close;
        var row = Ui.Row(7, new FontIcon { Glyph = TabGlyph(id), FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = TabLabel(id), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        // The changes tab counts the files git says changed.
        if (id == DockTabs.Changes) row.Children.Add(changesBadge);
        row.Children.Add(close);
        var tab = new ToggleButton
        {
            Content = row,
            Padding = new Thickness(10, 4, 6, 4),
            MinHeight = 32,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            IsChecked = id == layout.DockTab,
            ContextFlyout = TabMenu(id),
        };
        // Not chosen: flat. Chosen: lifted and outlined (the default style would fill it with the accent).
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            tab.Resources[$"ToggleButtonBackground{state}"] = state == "" ? none : Theme.Brush("Raised");
            tab.Resources[$"ToggleButtonBorderBrush{state}"] = none;
            tab.Resources[$"ToggleButtonForeground{state}"] = Theme.Brush("Muted");
            tab.Resources[$"ToggleButtonBackgroundChecked{state}"] = Theme.Brush("Raised");
            tab.Resources[$"ToggleButtonBorderBrushChecked{state}"] = Theme.Brush("Line");
            tab.Resources[$"ToggleButtonForegroundChecked{state}"] = Theme.Brush("Ink");
        }
        AutomationProperties.SetAutomationId(tab, $"WorkspaceTab-{id}");
        AutomationProperties.SetName(tab, TabLabel(id));
        ToolTipService.SetToolTip(tab, Loc.T("workspace.tab_tip", ("label", TabLabel(id)), ("number", DockTabs.All.ToList().IndexOf(id) + 1)));
        // A one-of-several strip: clicking the chosen tab again keeps it chosen.
        tab.Click += (_, _) => SelectTab(id);
        return tab;
    }

    /// <summary>Segoe Fluent Icons / MDL2 glyphs of the tabs.</summary>
    private static string TabGlyph(string id) => id switch
    {
        DockTabs.Changes => "\uE8AB",
        DockTabs.Browser => "\uE774",
        DockTabs.Files => "\uE8B7",
        DockTabs.Terminal => "\uE756",
        DockTabs.Tasks => "\uE121",
        DockTabs.Plan => "\uE7C3",
        DockTabs.Usage => "\uE9D9",
        DockTabs.History => "\uE8E5", // the branch mark under the message box
        _ => "\uE81C",
    };

    /// <summary>The strip shows the open tabs in order; the "+" has something to offer while one is closed.</summary>
    private void RebuildTabs()
    {
        if (tabStrip is null) return;
        tabStrip.Children.Clear();
        foreach (var id in layout.OpenTabs) tabStrip.Children.Add(dockTabs[id]);
        if (addTab is not null) addTab.IsEnabled = layout.OpenTabs.Count < DockTabs.All.Count;
        FitTabs();
    }

    /// <summary>
    /// Fits the open tabs to the dock's width: every tab is shown and measured, then, when they do not all fit beside the
    /// "+", the chosen tab is kept and the others are added in order while there is room; the rest go to the chevron menu.
    /// Deferred to after the layout that asked for it.
    /// </summary>
    private void FitTabs()
    {
        if (fitPending) return;
        fitPending = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            fitPending = false;
            if (tabStrip is null || addTab is null || moreTabs is null || !tabStrip.IsLoaded || dockWidth <= 12) return;
            foreach (var id in layout.OpenTabs) dockTabs[id].Visibility = Visibility.Visible;
            tabStrip.UpdateLayout();
            const double room = 32 + 2; // one small button and its gap
            double Of(string id) => dockTabs[id].ActualWidth + 2;
            var all = layout.OpenTabs.Sum(Of);
            // The dock's width less the strip's padding: the strip itself is as wide as its tabs want, so it cannot say.
            var available = dockWidth - 12 - room; // beside the "+"
            hiddenTabs = [];
            if (all > available)
            {
                available -= room; // and beside the chevron
                var kept = new HashSet<string> { layout.DockTab };
                var used = Of(layout.DockTab);
                foreach (var id in layout.OpenTabs.Where(id => id != layout.DockTab))
                {
                    if (used + Of(id) > available) continue;
                    kept.Add(id);
                    used += Of(id);
                }
                hiddenTabs = [.. layout.OpenTabs.Where(id => !kept.Contains(id))];
            }
            foreach (var id in layout.OpenTabs) dockTabs[id].Visibility = hiddenTabs.Contains(id) ? Visibility.Collapsed : Visibility.Visible;
            moreTabs.Visibility = hiddenTabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    /// <summary>The chevron's menu: the tabs that did not fit, each to pick or to close.</summary>
    private void FillMoreTabs()
    {
        if (morePanel is null) return;
        morePanel.Children.Clear();
        foreach (var id in hiddenTabs)
        {
            var pick = new Button
            {
                Content = Ui.Row(10, new FontIcon { Glyph = TabGlyph(id), FontSize = 13 }, new TextBlock { Text = TabLabel(id), FontSize = 13 }),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Foreground = Theme.Brush("Ink"),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
            };
            AutomationProperties.SetAutomationId(pick, $"WorkspaceTabMenu-{id}");
            AutomationProperties.SetName(pick, TabLabel(id));
            pick.Click += (_, _) =>
            {
                moreFlyout?.Hide();
                SelectTab(id);
            };
            var close = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
                Width = 28,
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(0),
                Foreground = Theme.Brush("Muted"),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetAutomationId(close, $"WorkspaceTabMenuClose-{id}");
            AutomationProperties.SetName(close, Loc.T("workspace.close_tab"));
            ToolTipService.SetToolTip(close, Loc.T("workspace.close_tab"));
            close.Click += (_, _) =>
            {
                CloseTab(id);
                hiddenTabs.Remove(id);
                if (hiddenTabs.Count == 0) moreFlyout?.Hide();
                else FillMoreTabs();
            };
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(close, 1);
            row.Children.Add(pick);
            row.Children.Add(close);
            morePanel.Children.Add(row);
        }
    }

    private void CloseTab(string id)
    {
        if (!layout.CloseTab(id)) return;
        // WP4: closing the terminal tab closes its WebView2 (and its shell goes with it; reopening
        // the tab starts a fresh one). The Browser tab's page goes the
        // same way. Other tabs keep what they hold, as before.
        if (id == DockTabs.Terminal) CloseTerminal();
        if (id == DockTabs.Browser) CloseWeb();
        RebuildTabs();
        ShowTab(layout.DockTab);
        save();
    }

    private static string TabLabel(string id) => id switch
    {
        DockTabs.Changes => Loc.T("workspace.changes"),
        DockTabs.Browser => Loc.T("workspace.tab_browser"),
        DockTabs.Files => Loc.T("workspace.tab_files"),
        DockTabs.Terminal => Loc.T("workspace.tab_terminal"),
        DockTabs.Tasks => Loc.T("workspace.tab_tasks"),
        DockTabs.Plan => Loc.T("workspace.tab_plan"),
        DockTabs.Usage => Loc.T("workspace.tab_usage"),
        DockTabs.History => Loc.T("workspace.tab_history"),
        _ => Loc.T("workspace.tab_activity"),
    };

    /// <summary>Puts the widths from the saved state and this window's size on the columns.</summary>
    private void ApplyLayout()
    {
        if (bodyWidth <= 0 || sessionsZone is null || dockZone is null || sessionsBar is null || dockBar is null) return;
        var zones = WorkspaceLayout.Compute(layout, bodyWidth, lastOpened);
        sessionsColumn.Width = new GridLength(zones.Left);
        sessionsBarColumn.Width = new GridLength(zones.LeftSplitter);
        dockBarColumn.Width = new GridLength(zones.RightSplitter);
        dockColumn.Width = new GridLength(zones.Right);
        if (Math.Abs(dockWidth - zones.Right) > 0.5)
        {
            dockWidth = zones.Right;
            FitTabs();
        }
        // A closed zone is collapsed, not just 0 wide: its web pages must not stay as a rectangle over the others.
        sessionsZone.Visibility = sessionsBar.Visibility = zones.LeftShown ? Visibility.Visible : Visibility.Collapsed;
        dockZone.Visibility = dockBar.Visibility = zones.RightShown ? Visibility.Visible : Visibility.Collapsed;
        if (rightZoneShown != zones.RightShown)
        {
            rightZoneShown = zones.RightShown;
            // The Usage tab's clock (and its 5 s refresh) runs only while it is on screen.
            if (layout.DockTab == DockTabs.Usage)
            {
                if (zones.RightShown) PaintUsagePane();
                else StopTurnClock();
            }
        }
        if (sessionsToggle is not null) sessionsToggle.Foreground = Theme.Brush(layout.LeftVisible ? "Accent" : "Muted");
        if (dockToggle is not null) dockToggle.Foreground = Theme.Brush(layout.RightVisible ? "Accent" : "Muted");
    }

    private void ToggleZone(WorkspaceSide side)
    {
        // The home page has no zones to show or hide.
        if (homeShown) return;
        var open = !layout.Visible(side);
        if (side == WorkspaceSide.Left) layout.LeftVisible = open;
        else layout.RightVisible = open;
        if (open) lastOpened = side;
        ApplyLayout();
        save();
        if (open && side == WorkspaceSide.Right && layout.DockTab == DockTabs.Terminal)
        {
            _ = StartTerminal();
            PostTerminal(new JsonObject { ["type"] = "focus" });
        }
    }

    /// <summary>A drag, an arrow key or a double click on a bar. The sessions bar grows its zone toward the end of the line, the dock bar shrinks its zone that way.</summary>
    private void WireBar(PaneSplitter bar, WorkspaceSide side)
    {
        var grow = side == WorkspaceSide.Left ? 1 : -1;
        double start = 0;
        double Now() => WorkspaceLayout.Compute(layout, bodyWidth, lastOpened).Width(side);
        bar.Started += () =>
        {
            start = Now();
            shield.Visibility = Visibility.Visible;
        };
        bar.Moved += total =>
        {
            WorkspaceLayout.Resize(layout, side, start + grow * total, bodyWidth, lastOpened);
            ApplyLayout();
        };
        bar.Completed += () =>
        {
            shield.Visibility = Visibility.Collapsed;
            save();
        };
        bar.Nudged += step =>
        {
            WorkspaceLayout.Resize(layout, side, Now() + grow * step, bodyWidth, lastOpened);
            ApplyLayout();
            save();
        };
        bar.ResetRequested += () =>
        {
            WorkspaceLayout.Reset(layout, side);
            ApplyLayout();
            save();
        };
    }

    /// <summary>The person picks a tab (strip, shortcut or the Changes button): the dock opens if it was closed.</summary>
    private void SelectTab(string id)
    {
        LeaveHome();
        id = DockTabs.Normalize(id);
        layout.OpenTab(id);
        RebuildTabs();
        if (!layout.RightVisible)
        {
            layout.RightVisible = true;
            lastOpened = WorkspaceSide.Right;
        }
        ShowTab(id);
        ApplyLayout();
        save();
    }

    /// <summary>Shows one pane of the dock and hides the others (hiding only: nothing is closed or stopped).</summary>
    private void ShowTab(string id)
    {
        foreach (var (key, pane) in dockPanes) pane.Visibility = key == id ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, tab) in dockTabs) tab.IsChecked = key == id;
        // The chosen tab shows its close button (the last open tab has none to close).
        foreach (var (key, close) in dockTabClose) close.Visibility = key == id && layout.OpenTabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        FitTabs();
        if (id == DockTabs.Plan) code?.SeenPlan();
        if (id == DockTabs.Tasks) code?.RefreshTasks();
        if (id == DockTabs.Usage)
        {
            code?.RefreshActivity(); // the zones and the turn's counts want the newest frame
            PaintUsagePane();
        }
        else
        {
            StopTurnClock();
        }
        if (id == DockTabs.Changes) _ = RefreshChanges();
        if (id == DockTabs.History) _ = RefreshHistory();
        SetMemoryLow(web, id != DockTabs.Browser);
        if (id == DockTabs.Terminal)
        {
            _ = StartTerminal();
            SetMemoryLow(terminal, false);
            PostTerminal(new JsonObject { ["type"] = "fit" });
            PostTerminal(new JsonObject { ["type"] = "focus" });
        }
        else SetMemoryLow(terminal, true);
    }

    /// <summary>WebView2 memory target (WP4): Low while the pane is not the one on screen.</summary>
    private static void SetMemoryLow(WebView2? view, bool low)
    {
        try
        {
            if (view?.CoreWebView2 is { } core)
            {
                core.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // the page is loading or going away
        }
    }

    /// <summary>Closes the terminal's WebView2 and shell (WP4); reopening the tab starts both again.</summary>
    private void CloseTerminal()
    {
        shell?.Dispose();
        shell = null;
        terminalStarted = false;
        try { terminal.Close(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private async Task RefreshChangesBadge()
    {
        var count = await Task.Run(() =>
        {
            try
            {
                return GitOutput("status", "--porcelain").Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(line => line.Trim().Length > 0);
            }
            catch (Exception)
            {
                return 0; // no git, or not a repository: no badge
            }
        });
        changesBadge.Text = count.ToString();
        changesBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border ChangesPane()
    {
        var actions = Ui.Row(4,
            Ui.Button(Loc.T("workspace.changes_diff"), ShowDiff, "ghost"),
            Ui.Button(Loc.T("workspace.changes_copy"), CopyChanges, "ghost"),
            Ui.Button(Loc.T("workspace.changes_send"), SendChanges, "ghost"));
        var body = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 4, Children = { ChangesHeader(), changesStatus, changesList, diffText } },
        };
        return Pane(TabLabel(DockTabs.Changes).ToUpperInvariant(), actions, body, "WorkspaceChangesPane");
    }

    private string ChangesText() => string.Join("\n", changedFiles.Select(file => $"{file.State} {file.Path}"));

    /// <summary>Call it off the window's thread only: it waits for git.</summary>
    private string GitOutput(params string[] args) => Git(args).GetAwaiter().GetResult().Output;

    private Task<GitResult> Git(params string[] args) =>
        Programs.Resolve("git") is { } git && Directory.Exists(root)
            ? Task.Run(() => GitRunner.Look(git, root, args))
            : Task.FromResult(new GitResult(false, "", ""));

    /// <summary>Reads git off the window's thread (a big folder takes a while) and lists at most this many files.</summary>
    private const int MaxChangeRows = 400;

    private async Task RefreshChanges()
    {
        if (changesOfTurn)
        {
            FillTurnChanges();
            return;
        }
        var folder = root;
        changesList.Children.Clear();
        changedFiles.Clear();
        diffText.Visibility = Visibility.Collapsed;
        try
        {
            if (Programs.Resolve("git") is null || !Directory.Exists(root))
            {
                changesStatus.Text = Loc.T("workspace.changes_no_git");
                return;
            }
            var status = await Git("status", "--porcelain", "-uall");
            var numstat = status.Ok ? (await Git("diff", "--numstat", "-z", "HEAD")).Output : "";
            if (folder != root) return;
            if (!status.Ok)
            {
                // Not a repository: say so, instead of "no changes" or an empty tab.
                changesAdded.Text = changesRemoved.Text = "";
                changesBadge.Visibility = Visibility.Collapsed;
                changesStatus.Text = Loc.T("workspace.changes_no_git");
                return;
            }
            var all = GitChanges.Parse(status.Output);
            changedFiles.Clear();
            changedFiles.AddRange(all.Take(MaxChangeRows));
            var (added, removed) = CountFiles(numstat);
            changesAdded.Text = added > 0 ? $"+{added}" : "";
            changesRemoved.Text = removed > 0 ? $"-{removed}" : "";
            changesStatus.Text = all.Count == 0 ? Loc.T("workspace.changes_empty") : Loc.T("turns.changed_files", ("n", all.Count));
            changesBadge.Text = all.Count.ToString();
            changesBadge.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillChangedFiles();
        }
        catch (Exception error)
        {
            changesStatus.Text = error.Message;
        }
    }

    /// <summary>The same working-tree diff opencode shows, capped so a huge repo cannot freeze the window.</summary>
    private async void ShowDiff()
    {
        var folder = root;
        try
        {
            var stat = await Git("diff", "--stat");
            var full = stat.Ok ? await Git("diff") : stat;
            if (folder != root) return;
            if (!full.Ok)
            {
                changesStatus.Text = Loc.T("workspace.changes_no_git");
                return;
            }
            var diff = stat.Output + "\n" + full.Output;
            diffText.Text = diff.Length > 30000 ? diff[..30000] + "\n…" : diff.TrimEnd();
            diffText.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            changesStatus.Text = error.Message;
        }
    }

    private void CopyChanges()
    {
        var text = ChangesText();
        if (text.Length == 0) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private void SendChanges()
    {
        if (App.Instance?.OpenChatId is { } chatId && ChangesText() is { Length: > 0 } text)
            App.Instance.OpenChatWithDraft(chatId, text);
    }

    // ---------- the terminal ----------

    private Border TerminalPane()
    {
        AutomationProperties.SetAutomationId(terminal, "WorkspaceTerminal");
        // The page refits itself when its size changes (debounced there); a size of 0 is a hidden pane and is ignored there.
        terminal.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 40 && e.NewSize.Height > 40) PostTerminal(new JsonObject { ["type"] = "fit" });
        };
        var actions = Ui.Row(4, termStatus,
            Ui.Button(Loc.T("workspace.terminal_clear"), () => PostTerminal(new JsonObject { ["type"] = "clear" }), "ghost"),
            Ui.Button(Loc.T("workspace.terminal_restart"), () =>
            {
                shell?.Dispose();
                shell = null;
                PostTerminal(new JsonObject { ["type"] = "clear" });
                StartShell();
            }, "ghost", "TerminalRestart"));
        return Pane(TabLabel(DockTabs.Terminal).ToUpperInvariant(), actions, terminal, "WorkspaceTerminalPane");
    }

    private async Task StartTerminal()
    {
        if (terminalStarted) return;
        terminalStarted = true;
        try
        {
            var core = await WebEngine.Start(terminal);
            WebContextMenu.TextOnly(core);
            core.SetVirtualHostNameToFolderMapping("app.mimi", System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "web"), CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += (_, args) =>
            {
                var message = JsonNode.Parse(args.WebMessageAsJson) as JsonObject;
                switch (message?["type"]?.GetValue<string>())
                {
                    case "ready":
                        size = (message["cols"]?.GetValue<int>() ?? 100, message["rows"]?.GetValue<int>() ?? 30);
                        terminalReady = true;
                        if (shell is null) StartShell();
                        break;
                    case "input":
                        shell?.Write(message["data"]?.GetValue<string>() ?? "");
                        break;
                    case "resize":
                        size = (message["cols"]?.GetValue<int>() ?? size.Cols, message["rows"]?.GetValue<int>() ?? size.Rows);
                        shell?.Resize(size.Cols, size.Rows);
                        break;
                }
            };
            terminal.Source = new Uri("https://app.mimi/terminal.html");
        }
        catch (Exception error)
        {
            terminalStarted = false;
            termStatus.Text = Loc.T("workspace.the_terminal_is_unavailable", ("message", error.Message));
        }
    }

    private void PostTerminal(JsonObject message)
    {
        try
        {
            terminal.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString());
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // the page is loading
        }
    }

    /// <summary>PowerShell (pwsh when installed) in the workspace folder, under ConPTY.</summary>
    private void StartShell()
    {
        // By full path: the terminal starts in the workspace folder, which agents write.
        var (command, isPwsh) = Mimi.Core.Desktop.Programs.TerminalShell();
        try
        {
            shell = new ConPty(command, Directory.Exists(root) ? root : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), size.Cols, size.Rows);
            termStatus.Text = isPwsh ? "pwsh" : "PowerShell";
            termStatus.Foreground = Theme.Brush("Ok");
            var queue = DispatcherQueue;
            shell.Output += text => queue.TryEnqueue(() => PostTerminal(new JsonObject { ["type"] = "output", ["data"] = text }));
            shell.Exited += () => queue.TryEnqueue(() =>
            {
                termStatus.Text = Loc.T("workspace.finished_press_restart");
                termStatus.Foreground = Theme.Brush("Warn");
            });
            PostTerminal(new JsonObject { ["type"] = "focus" });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or EntryPointNotFoundException)
        {
            termStatus.Text = Loc.T("workspace.could_not_start_the_shell", ("message", error.Message));
            termStatus.Foreground = Theme.Brush("Bad");
        }
    }
}
