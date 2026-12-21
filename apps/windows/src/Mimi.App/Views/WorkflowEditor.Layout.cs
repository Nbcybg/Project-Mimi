using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Mimi.App.Views;

/// <summary>
/// The editor's frame around the canvas. Upright window: back / name / run on top, a rail of quick nodes on the left,
/// a "tools" tab on the right edge, round buttons at the bottom and a node's settings as a sheet from below.
/// Wide window: a dark rail of the app's pages, the quick rail, the canvas with run / buttons / zoom under it, and the
/// node library (or the selected node's settings) on the right.
/// </summary>
internal sealed partial class WorkflowEditor
{
    private const double WideFrom = 900;

    private bool wide;
    private bool libraryOpen;
    private bool settingsOpen;
    private bool fitPending;

    private readonly ColumnDefinition navColumn = new() { Width = GridLength.Auto };
    private readonly ColumnDefinition quickColumn = new() { Width = GridLength.Auto };
    private readonly ColumnDefinition canvasColumn = new() { Width = new GridLength(1, GridUnitType.Star) };
    private readonly ColumnDefinition sideColumn = new() { Width = GridLength.Auto };
    private readonly RowDefinition sheetRow = new() { Height = new GridLength(0) };

    private readonly Grid topBar = new() { Padding = new Thickness(10, 6, 10, 6), ColumnSpacing = 8 };
    private readonly Grid bottomBar = new() { Padding = new Thickness(10, 6, 10, 10), ColumnSpacing = 8 };
    private readonly Border statusBar = new() { Padding = new Thickness(12, 0, 12, 4) };
    private readonly Border navRail = new() { Width = 56, Margin = new Thickness(8, 4, 0, 10), CornerRadius = new CornerRadius(22), Padding = new Thickness(0, 10, 0, 10) };
    private readonly Border quickRail = new() { Margin = new Thickness(8, 4, 6, 8), CornerRadius = new CornerRadius(24), Padding = new Thickness(4, 6, 4, 6), VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1) };
    private readonly StackPanel quickList = new() { Spacing = 8 };
    private readonly Border sheet = new() { CornerRadius = new CornerRadius(24, 24, 0, 0), BorderThickness = new Thickness(1, 1, 1, 0) };
    private readonly Border drawer = new() { CornerRadius = new CornerRadius(20, 0, 0, 20), BorderThickness = new Thickness(1, 1, 0, 1), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 4), Visibility = Visibility.Collapsed };
    private readonly Border side = new() { Width = 320, Margin = new Thickness(8, 6, 10, 10), CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1) };
    private readonly Grid library = new() { RowSpacing = 8, Padding = new Thickness(10, 10, 4, 6) };
    private readonly TextBox search = new() { CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 6, 0) };
    private readonly StackPanel libraryList = new() { Spacing = 6, Padding = new Thickness(0, 0, 12, 12) };
    private readonly HashSet<string> openGroups = ["triggers", "ai"];
    private ScrollViewer propsScroll = null!;
    private Button backButton = null!;
    private Button runButton = null!;
    private Button searchButton = null!;
    private Button toolsTab = null!;
    private Button addButton = null!;
    private MenuFlyout addMenu = null!;
    private StackPanel toolRow = null!;
    private StackPanel zoomRow = null!;

    /// <summary>The dots behind the nodes.</summary>
    private readonly Path dots = new() { IsHitTestVisible = false, StrokeThickness = 2, StrokeDashArray = [1, 10] };
    private (double Width, double Height) dotted;

    private static Button Round(string glyph, string id, string name, string tip, Action? act = null, double size = 42)
    {
        var button = new Button
        {
            Width = size,
            Height = size,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            Content = new FontIcon { Glyph = glyph, FontSize = size * 0.38 },
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, tip);
        if (act is not null) button.Click += (_, _) => act();
        return button;
    }

    private void BuildShell()
    {
        backButton = Round("\uE72B", "BackButton", Loc.T("common.back_2"), Loc.T("common.back_2"), () => App.Instance?.Back(), 38);

        var runText = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        runText.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 13 });
        runText.Children.Add(new TextBlock { Text = Loc.T("flow.run"), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        runButton = new Button { Content = runText, Height = 38, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(19) };
        AutomationProperties.SetAutomationId(runButton, "RunWorkflow");
        AutomationProperties.SetName(runButton, Loc.T("flow.run"));
        ToolTipService.SetToolTip(runButton, Loc.T("flow.save_then_run_with_the_typed"));
        runButton.Click += (_, _) => _ = Run();

        searchButton = Round("\uE721", "SearchNodes", Loc.T("common.search"), Loc.T("common.search"), () =>
        {
            libraryOpen = true;
            UpdatePanels();
            search.Focus(FocusState.Programmatic);
        }, 38);

        var more = Round("\uE712", "MoreWorkflow", Loc.T("flow.more"), Loc.T("flow.more"));
        more.Flyout = More();
        toolRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        toolRow.Children.Add(Round("\uE74E", "SaveWorkflow", Loc.T("common.save"), Loc.T("common.save"), () => _ = Save()));
        toolRow.Children.Add(Round("\uE70B", "AddNote", Loc.T("flow.add_a_note"), Loc.T("flow.add_a_note"), AddNote));
        toolRow.Children.Add(Round("\uE713", "WorkflowSettings", Loc.T("flow.workflow_settings"), Loc.T("flow.workflow_settings"), ToggleSettings));
        toolRow.Children.Add(Round("\uE7A7", "UndoWorkflow", Loc.T("common.undo"), Loc.T("flow.undo_ctrl_z"), Undo));
        toolRow.Children.Add(Round("\uE7A6", "RedoWorkflow", Loc.T("flow.redo"), Loc.T("flow.redo_ctrl_y"), Redo));
        toolRow.Children.Add(more);

        zoomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        zoomRow.Children.Add(Round("\uE738", "ZoomOut", "−", "−", () => CanvasPan.Zoom(scroller, 1 / 1.2), 36));
        zoomRow.Children.Add(Round("\uE710", "ZoomIn", "+", "+", () => CanvasPan.Zoom(scroller, 1.2), 36));

        addMenu = new MenuFlyout();
        addMenu.Opening += (_, _) => FillAddMenu(addMenu);
        addButton = Round("\uE710", "AddNode", Loc.T("flow.add_node"), Loc.T("flow.add_node"));
        addButton.Flyout = addMenu;
        quickRail.Child = new ScrollViewer { Content = quickList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };

        // The words of the tab read upwards; a rotation does not change layout, so it sits on a canvas.
        var words = new TextBlock { Text = Loc.T("flow.tools_tab"), Width = 80, Height = 18, TextAlignment = TextAlignment.Center, FontSize = 12, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform { Angle = -90 } };
        Canvas.SetLeft(words, -31);
        Canvas.SetTop(words, 31);
        var turned = new Canvas { Width = 18, Height = 80 };
        turned.Children.Add(words);
        toolsTab = new Button { Content = turned, Padding = new Thickness(4, 6, 4, 6), MinWidth = 0, CornerRadius = new CornerRadius(12, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(toolsTab, "ToolsTab");
        AutomationProperties.SetName(toolsTab, Loc.T("flow.tools_tab"));
        toolsTab.Click += (_, _) =>
        {
            libraryOpen = !libraryOpen;
            UpdatePanels();
        };

        search.PlaceholderText = Loc.T("common.search");
        AutomationProperties.SetAutomationId(search, "LibrarySearch");
        AutomationProperties.SetName(search, Loc.T("common.search"));
        search.TextChanged += (_, _) => FillLibrary();
        library.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        library.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        library.Children.Add(search);
        var listScroll = new ScrollViewer { Content = libraryList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(listScroll, 1);
        library.Children.Add(listScroll);

        // The right padding is wider than the scroll bar, so it never lies over a button.
        propsScroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(14, 12, 18, 14) };
        statusBar.Child = status;
        statusBar.Visibility = Visibility.Collapsed;

        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var root = new Grid();
        root.ColumnDefinitions.Add(navColumn);
        root.ColumnDefinitions.Add(quickColumn);
        root.ColumnDefinitions.Add(canvasColumn);
        root.ColumnDefinitions.Add(sideColumn);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
        root.RowDefinitions.Add(sheetRow);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var part in new FrameworkElement[] { topBar, statusBar, navRail, quickRail, scroller, toolsTab, drawer, sheet, bottomBar, side }) root.Children.Add(part);
        Content = root;

        SizeChanged += (_, args) =>
        {
            var now = args.NewSize.Width >= WideFrom;
            if (now != wide)
            {
                wide = now;
                libraryOpen = false;
                Arrange();
                if (selected is { } id && draft?.Node(id) is { } node && WorkflowDraft.Position(node) is { } place) Reveal(place.X, place.Y);
            }
            drawer.Width = Math.Min(300, Math.Max(220, args.NewSize.Width - 76));
        };
        scroller.SizeChanged += (_, _) =>
        {
            SizeCanvas();
            ApplyFit();
        };
        scroller.ViewChanged += (_, args) =>
        {
            if (!args.IsIntermediate) SizeCanvas();
        };

        Arrange();
        PaintShell();
        FillQuickRail();
        FillLibrary();
    }

    private static void Put(FrameworkElement element, int row, int column, int rows = 1, int columns = 1)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetRowSpan(element, rows);
        Grid.SetColumnSpan(element, columns);
    }

    /// <summary>Moves the parts to where this width wants them.</summary>
    private void Arrange()
    {
        topBar.Children.Clear();
        bottomBar.Children.Clear();

        topBar.Children.Add(backButton);
        Put(backButton, 0, 0);
        topBar.Children.Add(heading);
        Put(heading, 0, 1);

        var bottomTools = toolRow;
        bottomBar.Children.Add(bottomTools);
        if (wide)
        {
            bottomBar.Children.Add(runButton);
            Put(runButton, 0, 0);
            Put(bottomTools, 0, 1);
            bottomBar.Children.Add(zoomRow);
            Put(zoomRow, 0, 2);
        }
        else
        {
            topBar.Children.Add(runButton);
            Put(runButton, 0, 2);
            topBar.Children.Add(searchButton);
            Put(searchButton, 0, 3);
            Put(bottomTools, 0, 0, columns: 3);
        }

        navRail.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        side.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        toolsTab.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;

        Put(navRail, 0, 0, rows: 5);
        if (wide)
        {
            Put(quickRail, 0, 1, rows: 5);
            Put(topBar, 0, 2);
            Put(statusBar, 1, 2);
            Put(scroller, 2, 2, rows: 2);
            Put(bottomBar, 4, 2);
            Put(side, 0, 3, rows: 5);
        }
        else
        {
            Put(topBar, 0, 0, columns: 4);
            Put(statusBar, 1, 0, columns: 4);
            Put(quickRail, 2, 1);
            Put(scroller, 2, 2, columns: 2);
            Put(toolsTab, 2, 2, columns: 2);
            Put(drawer, 2, 2, columns: 2);
            Put(sheet, 3, 0, columns: 4);
            Put(bottomBar, 4, 0, columns: 4);
        }
        UpdatePanels();
    }

    /// <summary>Which of the library and the settings is on screen, and where.</summary>
    private void UpdatePanels()
    {
        if (propsScroll is null) return;
        var props = draft is not null && (selected is not null || selectedLink is not null || settingsOpen);
        if (wide)
        {
            sheet.Child = null;
            drawer.Child = null;
            sheet.Visibility = Visibility.Collapsed;
            drawer.Visibility = Visibility.Collapsed;
            sheetRow.Height = new GridLength(0);
            sheetRow.MaxHeight = double.PositiveInfinity;
            FrameworkElement shown = props ? propsScroll : library;
            if (!ReferenceEquals(side.Child, shown)) side.Child = shown;
            return;
        }
        side.Child = null;
        if (!ReferenceEquals(sheet.Child, propsScroll)) sheet.Child = propsScroll;
        if (!ReferenceEquals(drawer.Child, library)) drawer.Child = library;
        sheet.Visibility = props ? Visibility.Visible : Visibility.Collapsed;
        sheetRow.MaxHeight = 520;
        sheetRow.Height = props ? new GridLength(1.3, GridUnitType.Star) : new GridLength(0);
        drawer.Visibility = libraryOpen ? Visibility.Visible : Visibility.Collapsed;
        toolsTab.Visibility = libraryOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PaintShell()
    {
        var panelBrush = Theme.Brush("Panel");
        var line = Theme.Brush("Line");
        scroller.Background = Theme.Brush("Bg");
        dots.Stroke = Theme.Brush("LineStrong");
        foreach (var border in new[] { quickRail, sheet, drawer, side })
        {
            border.Background = panelBrush;
            border.BorderBrush = line;
        }
        runButton.Background = Theme.Brush("Strong");
        runButton.Foreground = Theme.Brush("StrongInk");
        addButton.Background = Theme.Brush("Strong");
        addButton.Foreground = Theme.Brush("StrongInk");
        PaintNav();
        PaintSettingsButton();
    }

    private void PaintSettingsButton()
    {
        if (toolRow?.Children[2] is not Button gear) return;
        if (settingsOpen && selected is null && selectedLink is null)
        {
            gear.Background = Theme.Brush("Strong");
            gear.Foreground = Theme.Brush("StrongInk");
            return;
        }
        // Off, it looks like the buttons beside it.
        gear.ClearValue(Control.BackgroundProperty);
        gear.ClearValue(Control.ForegroundProperty);
    }

    /// <summary>The app's pages, down the left of a wide window. Dark in either theme.</summary>
    private void PaintNav()
    {
        var dark = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 22, 31));
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        navRail.Background = dark;
        Button Go(string glyph, string id, string name, Action act, bool here = false)
        {
            var button = Round(glyph, id, name, name, act, 40);
            button.Background = here ? white : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = here ? dark : white;
            button.BorderThickness = new Thickness(0);
            return button;
        }
        var pages = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        pages.Children.Add(Go("\uE8BD", "NavChats", "Mimi", () => App.Instance?.ShowChats()));
        pages.Children.Add(Go("\uE99A", "NavAgents", Loc.T("common.assistants"), () => App.Instance?.ShowManage(Page.Agents)));
        pages.Children.Add(Go("\uE80A", "NavHub", Loc.T("common.shared_hub"), () => App.Instance?.ShowManage(Page.Hub)));
        pages.Children.Add(Go("\uE9D5", "NavWorkflows", Loc.T("common.automation"), () => App.Instance?.Back(), here: true));
        var foot = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        foot.Children.Add(Go("\uE897", "NavSetup", Loc.T("common.setup_assistant"), () => App.Instance?.ShowManage(Page.Overseer)));
        foot.Children.Add(Go("\uE713", "NavSettings", Loc.T("common.settings"), () => App.Instance?.ShowManage(Page.MimiSettings)));
        var rail = new Grid();
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.Children.Add(pages);
        Grid.SetRow(foot, 1);
        rail.Children.Add(foot);
        navRail.Child = rail;
    }

    private void ToggleSettings()
    {
        settingsOpen = !(settingsOpen && selected is null && selectedLink is null);
        libraryOpen = false;
        Select(null);
    }

    /// <summary>The workflow's own settings on screen (something there is missing, or the person asked).</summary>
    private void ShowSettings()
    {
        settingsOpen = true;
        libraryOpen = false;
        Select(null);
    }

    // ---------- node types: their groups, icons and colours ----------

    private static readonly string[] Groups = ["triggers", "ai", "data", "files", "flow", "other"];

    private static string GroupOf(string type) =>
        WorkflowDraft.IsTrigger(type) ? "triggers"
        : type is "agent" or "agent_call" or "llm" or "classify" or "extract" or "knowledge" ? "ai"
        : type is "set" or "code" or "filter" or "sort" or "limit" or "aggregate" or "remove_duplicates" or "split_out" or "datetime" or "json_schema" or "debug" or "assert" or "plugin" ? "data"
        : type is "file" or "extract_file" or "sheets" ? "files"
        : type is "if" or "switch" or "merge" or "wait" or "stop" or "loop" or "workflow" or "approval" or "respond" ? "flow"
        : "other";

    private static string GroupName(string group) => group switch
    {
        "triggers" => Loc.T("flow.triggers"),
        "ai" => Loc.T("flow.ai_menu"),
        "data" => Loc.T("flow.data"),
        "files" => Loc.T("flow.files"),
        "flow" => Loc.T("flow.branching_control"),
        _ => Loc.T("flow.services_other"),
    };

    private static Windows.UI.Color ColourOf(string group) => group switch
    {
        "triggers" => Windows.UI.Color.FromArgb(255, 232, 106, 146),
        "ai" => Windows.UI.Color.FromArgb(255, 139, 124, 246),
        "data" => Windows.UI.Color.FromArgb(255, 76, 141, 246),
        "files" => Windows.UI.Color.FromArgb(255, 79, 174, 106),
        "flow" => Windows.UI.Color.FromArgb(255, 242, 163, 60),
        _ => Windows.UI.Color.FromArgb(255, 138, 147, 168),
    };

    private static string GlyphOf(string type) => type switch
    {
        "agent" or "agent_call" => "\uE99A",
        "llm" => "\uE950",
        "classify" => "\uE8EC",
        "knowledge" => "\uE8F1",
        "set" => "\uE70F",
        "code" => "\uE943",
        "filter" => "\uE71C",
        "sort" => "\uE8CB",
        "datetime" => "\uE787",
        "file" or "extract_file" => "\uE8A5",
        "sheets" => "\uE80A",
        "if" or "switch" => "\uE8AB",
        "wait" => "\uE916",
        "stop" => "\uE71A",
        "loop" => "\uE8EE",
        "approval" => "\uE73E",
        "chat" => "\uE8BD",
        "http" => "\uE774",
        _ => GroupOf(type) switch
        {
            "triggers" => "\uE945",
            "ai" => "\uE950",
            "data" => "\uE9D9",
            "files" => "\uE8A5",
            "flow" => "\uE8AB",
            _ => "\uE774",
        },
    };

    /// <summary>The colour laid thinly over the theme's panel: an opaque pastel, so dots and lines do not show through.</summary>
    private static SolidColorBrush Tint(Windows.UI.Color colour, double amount)
    {
        var under = (Theme.Brush("Panel") as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.White;
        byte Mix(byte from, byte to) => (byte)(from + (to - from) * amount);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, Mix(under.R, colour.R), Mix(under.G, colour.G), Mix(under.B, colour.B)));
    }

    // ---------- the quick rail and the library ----------

    private void FillQuickRail()
    {
        quickList.Children.Clear();
        quickList.Children.Add(addButton);
        foreach (var type in new[] { "agent", "llm", "set", "if", "code", "file", "chat" })
        {
            if (Spec(type) is not { } spec) continue;
            var label = spec.S("label") is { Length: > 0 } named ? named : type;
            var colour = ColourOf(GroupOf(type));
            var button = Round(GlyphOf(type), $"quick-{type}", label, label, () => Pick(type, label));
            button.Background = Tint(colour, 0.2);
            button.Foreground = new SolidColorBrush(colour);
            quickList.Children.Add(button);
        }
    }

    private void Pick(string type, string label)
    {
        libraryOpen = false;
        AddNode(type, label);
        UpdatePanels();
    }

    private void FillLibrary()
    {
        libraryList.Children.Clear();
        if (nodeTypes.Count == 0)
        {
            libraryList.Children.Add(Ui.Hint(Loc.T("flow.loading_node_types")));
            return;
        }
        var wanted = search.Text.Trim();
        bool Matches(string text) => wanted.Length == 0 || text.Contains(wanted, StringComparison.CurrentCultureIgnoreCase);
        foreach (var group in Groups)
        {
            var items = new StackPanel { Spacing = 4 };
            foreach (var spec in nodeTypes)
            {
                var type = spec.S("type");
                if (GroupOf(type) != group) continue;
                var label = spec.S("label") is { Length: > 0 } named ? named : type;
                var description = spec.S("description");
                if (!Matches($"{label} {type} {description}")) continue;
                items.Children.Add(LibraryItem($"lib-{type}", type, label, description, () => Pick(type, label)));
            }
            if (items.Children.Count > 0) libraryList.Children.Add(LibraryGroup(group, GroupName(group), items, wanted.Length > 0));
        }
        var presets = new StackPanel { Spacing = 4 };
        foreach (var preset in NodePresets.Read(session.UiValues))
        {
            if (!Matches($"{preset.Title} {preset.Type} {preset.Description}")) continue;
            presets.Children.Add(LibraryItem($"lib-preset-{preset.Id}", preset.Type, preset.Title, preset.Description, () =>
            {
                libraryOpen = false;
                AddPreset(preset);
                UpdatePanels();
            }));
        }
        if (presets.Children.Count > 0) libraryList.Children.Add(LibraryGroup("presets", Loc.T("flow.my_presets"), presets, wanted.Length > 0));
    }

    private Expander LibraryGroup(string key, string name, StackPanel items, bool searching)
    {
        var group = new Expander
        {
            Header = name,
            Content = items,
            IsExpanded = searching || openGroups.Contains(key),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(group, $"lib-group-{key}");
        group.Expanding += (_, _) => openGroups.Add(key);
        group.Collapsed += (_, _) => openGroups.Remove(key);
        Motion.Accordion(group);
        return group;
    }

    private static Button LibraryItem(string id, string type, string label, string description, Action act)
    {
        var colour = ColourOf(GroupOf(type));
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(11),
            Background = Tint(colour, 0.22),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon { Glyph = GlyphOf(type), FontSize = 16, Foreground = new SolidColorBrush(colour) },
        });
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description.Length > 0) text.Children.Add(new TextBlock { Text = description, FontSize = 11, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        if (description.Length > 0) ToolTipService.SetToolTip(button, description);
        button.Click += (_, _) => act();
        return button;
    }

    // ---------- the canvas ----------

    /// <summary>Where the nodes and notes end.</summary>
    private (double Width, double Height) Extent()
    {
        double width = 0, height = 0;
        if (draft is null) return (width, height);
        foreach (var node in draft.NodeList)
        {
            var (x, y) = WorkflowDraft.Position(node) ?? (60, 60);
            width = Math.Max(width, x + CardWidth);
            height = Math.Max(height, y + CardHeight(Outputs(node).Count));
        }
        foreach (var note in draft.NoteList)
        {
            var (x, y) = NotePlace(note);
            width = Math.Max(width, x + NoteSize(note).Width);
            height = Math.Max(height, y + NoteSize(note).Height);
        }
        return (width, height);
    }

    /// <summary>Room past the last node, and never smaller than the view (the dots cover all of it).</summary>
    private void SizeCanvas()
    {
        var extent = Extent();
        var zoom = Math.Clamp(scroller.ZoomFactor, 0.3f, 1f);
        var width = Math.Ceiling(Math.Max(extent.Width + 200, scroller.ActualWidth / zoom));
        var height = Math.Ceiling(Math.Max(extent.Height + 200, scroller.ActualHeight / zoom));
        if (canvas.Width != width) canvas.Width = width;
        if (canvas.Height != height) canvas.Height = height;
        if (dotted == (width, height)) return;
        dotted = (width, height);
        var lines = new GeometryGroup();
        // Over the gutter too, on the same 22-unit grid.
        var spill = 22 * Math.Floor(Gutter / 22);
        for (var y = 11.0 - spill; y < height + Gutter; y += 22) lines.Children.Add(new LineGeometry { StartPoint = new Point(10 - spill, y), EndPoint = new Point(width + Gutter, y) });
        dots.Data = lines;
    }

    /// <summary>A workflow just opened is shrunk to fit the width, but not so far that its names cannot be read.</summary>
    private void ApplyFit()
    {
        if (!fitPending || draft is null || scroller.ActualWidth <= 0) return;
        fitPending = false;
        // Room for the "+" after the last node, and for the tools tab on the right edge of an upright window.
        var zoom = (float)Math.Clamp(scroller.ActualWidth / (Extent().Width + (wide ? 60 : 80)), 0.6, 1);
        // The viewer may not have measured the new extent yet; a second pass lands it.
        ViewFrom(zoom, animate: false);
        DispatcherQueue.TryEnqueue(() => ViewFrom(zoom, animate: false));
    }

    /// <summary>
    /// Brings the node just selected (or added) into view: the settings sheet takes the lower half of an upright
    /// window and could cover it.
    /// </summary>
    private void Reveal(double x, double y) => DispatcherQueue.TryEnqueue(() =>
    {
        UpdateLayout(); // the sheet must have taken its place before the view is measured
        var zoom = scroller.ZoomFactor;
        // The nearest offset that shows the whole card; the one it has when the card is in view already.
        double Near(double offset, double view, double start, double size) =>
            (start + Gutter) * zoom - 12 < offset ? Math.Max(0, (start + Gutter) * zoom - 12)
            : (start + Gutter + size) * zoom + 40 > offset + view ? (start + Gutter + size) * zoom + 40 - view
            : offset;
        scroller.ChangeView(Near(scroller.HorizontalOffset, scroller.ActualWidth, x, CardWidth), Near(scroller.VerticalOffset, scroller.ActualHeight, y, 112), null);
    });

    /// <summary>The small round button in the middle of a connection.</summary>
    private Button LinkButton(Point at, string from, string output, string to)
    {
        var button = Round("\uE70F", $"link-{from}-{to}", $"{Loc.T("flow.connections")} {from} → {to}", Loc.T("flow.connections"), () =>
        {
            selectedLink = (from, output, to);
            selected = null;
            settingsOpen = false;
            DrawLinks();
            ShowPanel();
        }, 24);
        button.MinHeight = 0;
        button.Background = Theme.Brush("Panel");
        Canvas.SetLeft(button, at.X - 12);
        Canvas.SetTop(button, at.Y - 12);
        return button;
    }

    /// <summary>The "+" after a node that leads nowhere yet: adds the next step, already connected.</summary>
    private Button NextButton(Point port, string from)
    {
        Button button = null!;
        button = Round("\uE710", $"next-{from}", $"{Loc.T("flow.add_node")} {from}", Loc.T("flow.add_node"), () =>
        {
            // Where it was, asked before selecting redraws the canvas and removes it.
            var at = button.TransformToVisual(this).TransformPoint(new Point(26, 12));
            Select(from);
            addMenu.ShowAt(this, at);
        }, 26);
        button.MinHeight = 0;
        button.Background = Theme.Brush("Panel");
        Canvas.SetLeft(button, port.X + 14);
        Canvas.SetTop(button, port.Y - 13);
        return button;
    }
}
