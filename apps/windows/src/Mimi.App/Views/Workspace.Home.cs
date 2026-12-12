using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The Workspace's home page, shown while no session is open: the projects on the left (with settings and help under
/// them), and on the right the chosen project's sessions by day, under a search box. It takes the place of the three zones.
/// </summary>
internal sealed partial class Workspace
{
    private static readonly Uri HelpPage = new("https://github.com/Nbcybg/Project-Mimi/blob/main/docs/user-guide.md");

    private readonly TextBox homeSearch = new() { FontSize = 13, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly StackPanel homeProjects = new() { Spacing = 2 };
    private readonly StackPanel homeRows = new() { Spacing = 2 };
    private Grid? homeView;
    private Grid? zonesBody;
    /// <summary>The person pressed Home: it shows even with words waiting in the box.</summary>
    private bool homeAsked;
    private bool homeShown;
    private bool homeArchived;
    /// <summary>The person asked for a new session: the chat shows, empty, instead of the home page.</summary>
    private bool composingNew;
    /// <summary>The project the home page lists; null = the folder the Workspace works in.</summary>
    private string? homeProject;

    private string HomeProject => homeProject ?? root;

    private FrameworkElement BuildHome()
    {
        homeSearch.Foreground = Theme.Brush("Ink");
        AutomationProperties.SetAutomationId(homeSearch, "WorkspaceHomeSearch");
        homeSearch.TextChanged += (_, _) => FillHomeRows();
        var searchRow = new Grid { ColumnSpacing = 8 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(homeSearch, 1);
        searchRow.Children.Add(new FontIcon { Glyph = "", FontSize = 13, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        searchRow.Children.Add(homeSearch);
        var searchBox = new Border { Child = searchRow, Background = Theme.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 3, 6, 3), Margin = new Thickness(0, 0, 0, 18) };

        var add = SmallButton("", Loc.T("workspace.home_add_project"), "WorkspaceHomeAddProject");
        add.Click += (_, _) => _ = ChooseRoot();
        var head = new Grid { Margin = new Thickness(8, 0, 0, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        head.Children.Add(new TextBlock { Text = Loc.T("workspace.home_projects"), FontSize = 12.5, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(add);

        var settings = NavRow("", Loc.T("workspace.home_settings"), "WorkspaceHomeSettings");
        settings.Foreground = Theme.Brush("Muted");
        settings.Click += (_, _) => showSettings?.Invoke();
        var help = NavRow("", Loc.T("workspace.home_help"), "WorkspaceHomeHelp");
        help.Foreground = Theme.Brush("Muted");
        help.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(HelpPage);
        var side = new StackPanel { Children = { head, homeProjects, new StackPanel { Margin = new Thickness(0, 18, 0, 0), Spacing = 2, Children = { settings, help } } } };
        var sideScroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        var list = new ScrollViewer { Content = homeRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };

        var inner = new Grid { MaxWidth = 1040, ColumnSpacing = 32, Padding = new Thickness(20, 20, 20, 12) };
        var sideColumn = new ColumnDefinition { Width = new GridLength(240) };
        inner.ColumnDefinitions.Add(sideColumn);
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(searchBox, 1);
        Grid.SetRow(sideScroll, 1);
        Grid.SetRow(list, 1);
        Grid.SetColumn(list, 1);
        inner.Children.Add(searchBox);
        inner.Children.Add(sideScroll);
        inner.Children.Add(list);

        homeView = new Grid { Visibility = Visibility.Collapsed, Background = Theme.Brush("Panel") };
        AutomationProperties.SetAutomationId(homeView, "WorkspaceHomePage");
        homeView.Children.Add(inner);
        // A narrow (portrait) window gives the sessions the room.
        homeView.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 760;
            sideColumn.Width = new GridLength(narrow ? 170 : 240);
            inner.ColumnSpacing = narrow ? 14 : 32;
        };
        return homeView;
    }

    /// <summary>Back to the home page: the open session is put away (it goes on working on the core).</summary>
    private void GoHome()
    {
        composingNew = false;
        homeAsked = true;
        homeArchived = false;
        homeProject = null;
        code?.Close();
        PaintChat();
    }

    /// <summary>The home page stands in for the zones while no session is open, none is being written, and the core has some.</summary>
    private void UpdateHome()
    {
        if (homeView is null || code is null) return;
        if (code.Timeline is not null) composingNew = false;
        // A list that arrives late does not take the box away from someone already writing in it.
        var show = code.Timeline is null && !composingNew && board is { Loaded: true, Sessions.Count: > 0 }
            && (homeShown || homeAsked || composer.Text.Length == 0);
        homeView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Collapsed, not covered: the keyboard must not reach controls that are out of sight.
        if (zonesBody is not null) zonesBody.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (sessionsToggle is not null) sessionsToggle.IsEnabled = !show;
        if (dockToggle is not null) dockToggle.IsEnabled = !show;
        if (show == homeShown) return;
        homeShown = show;
        homeAsked = false;
        if (show) FillHome();
    }

    /// <summary>Something asked for the zones (a dock tab, a new session) while the home page showed.</summary>
    private void LeaveHome()
    {
        if (!homeShown) return;
        composingNew = true;
        UpdateHome();
    }

    private void FillHome()
    {
        if (!homeShown) return;
        FillHomeProjects();
        FillHomeRows();
    }

    /// <summary>The folders with sessions (the newest first), then the ones opened lately.</summary>
    private List<string> Projects()
    {
        var sessions = board?.Sessions ?? [];
        var folders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string folder)
        {
            if (folder.Length > 0 && seen.Add(CodeSessionRows.FolderKey(folder))) folders.Add(folder);
        }
        foreach (var session in sessions.Where(session => !session.Archived).OrderByDescending(session => session.LastMessageAt, StringComparer.Ordinal)) Add(session.Folder);
        foreach (var folder in layout.RecentFolders.Prepend(root))
            if (Directory.Exists(folder)) Add(folder);
        // Steady by name, so a project does not jump about when one of its sessions speaks.
        return folders.OrderBy(FolderName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static Border ProjectTile(string folder, double size)
    {
        var name = FolderName(folder);
        var letter = new TextBlock { Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "·", FontSize = size * 0.6, FontWeight = FontWeights.Bold, Foreground = Theme.Brush("Ink"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(4), Background = Theme.Brush("Raised"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), Child = letter, VerticalAlignment = VerticalAlignment.Center };
    }

    private void FillHomeProjects()
    {
        homeProjects.Children.Clear();
        var chosen = CodeSessionRows.FolderKey(HomeProject);
        foreach (var folder in Projects())
        {
            var selected = string.Equals(CodeSessionRows.FolderKey(folder), chosen, StringComparison.OrdinalIgnoreCase);
            var name = new TextBlock { Text = FolderName(folder), FontSize = 13, Foreground = Theme.Brush(selected ? "Ink" : "Muted"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(name, 1);
            content.Children.Add(ProjectTile(folder, 18));
            content.Children.Add(name);
            var row = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = selected ? Theme.Brush("Raised") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(6),
            };
            AutomationProperties.SetAutomationId(row, $"WorkspaceHomeProject-{FolderName(folder)}");
            AutomationProperties.SetName(row, FolderName(folder));
            ToolTipService.SetToolTip(row, folder);
            row.Click += (_, _) => ChooseProject(folder);
            homeProjects.Children.Add(row);
        }
    }

    /// <summary>Lists that project, and the Workspace works in it (when this computer has the folder).</summary>
    private void ChooseProject(string folder)
    {
        homeProject = folder;
        homeArchived = false;
        if (!string.Equals(CodeSessionRows.FolderKey(folder), CodeSessionRows.FolderKey(root), StringComparison.OrdinalIgnoreCase)) SwitchRoot(folder);
        FillHome();
    }

    private void FillHomeRows()
    {
        homeRows.Children.Clear();
        homeSearch.PlaceholderText = Loc.T("workspace.home_search", ("project", FolderName(HomeProject)));
        AutomationProperties.SetName(homeSearch, homeSearch.PlaceholderText);
        if (!homeShown || board is null) return;

        var filter = new CodeSessionFilter(Text: homeSearch.Text, Archived: homeArchived, Folder: HomeProject);
        var now = DateTimeOffset.Now;
        var shown = board.Sessions.Where(session => CodeSessionRows.Matches(session, filter, now))
            .OrderByDescending(session => session.Pinned)
            .ThenByDescending(session => session.LastMessageAt, StringComparer.Ordinal)
            .ToList();

        var add = NavRow("", Loc.T("workspace.sessions_new"), "WorkspaceHomeNew");
        add.HorizontalAlignment = HorizontalAlignment.Right;
        add.Foreground = Theme.Brush("Muted");
        add.Click += (_, _) => NewSession();

        var first = true;
        (string Bucket, string Label)[] groups =
        [
            ("today", Loc.T("workspace.group_today")),
            ("yesterday", Loc.T("workspace.group_yesterday")),
            ("earlier", Loc.T("workspace.group_earlier")),
        ];
        foreach (var (bucket, label) in groups)
        {
            var members = shown.Where(session => CodeSessionRows.TimeBucket(session, now) is var at && (at == bucket || bucket == "earlier" && at is "week" or "older")).ToList();
            if (members.Count == 0) continue;
            homeRows.Children.Add(HomeHeading(label, first ? add : null));
            first = false;
            foreach (var session in members) homeRows.Children.Add(HomeRow(session));
        }

        if (shown.Count == 0)
        {
            homeRows.Children.Add(HomeHeading("", add));
            var none = Ui.Hint(Loc.T(homeSearch.Text.Trim().Length > 0 ? "workspace.sessions_none" : "workspace.home_empty"), "Faint");
            none.Margin = new Thickness(8, 4, 8, 0);
            none.TextWrapping = TextWrapping.Wrap;
            homeRows.Children.Add(none);
        }

        var archived = board.Sessions.Count(session => CodeSessionRows.Matches(session, new CodeSessionFilter(Archived: true, Folder: HomeProject), now));
        if (archived == 0 && !homeArchived) return;
        var toggle = Ui.Button(homeArchived ? Loc.T("workspace.home_archived_back") : Loc.T("workspace.home_archived", ("n", archived)), () =>
        {
            homeArchived = !homeArchived;
            FillHomeRows();
        }, "ghost", "WorkspaceHomeArchived");
        toggle.Margin = new Thickness(0, 16, 0, 0);
        toggle.Foreground = Theme.Brush("Faint");
        homeRows.Children.Add(toggle);
    }

    private static Grid HomeHeading(string label, FrameworkElement? action)
    {
        var line = new Grid { Margin = new Thickness(0, 10, 0, 6), MinHeight = 30 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Theme.Brush("Muted"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (action is null) return line;
        Grid.SetColumn(action, 1);
        line.Children.Add(action);
        return line;
    }

    private Button HomeRow(CodeSessionView session)
    {
        var name = session.Title.Length > 0 ? session.Title : Loc.T("workspace.session_untitled");
        // The thin bar at the head of the line marks what has not been read.
        var bar = new Border { Width = 2, Height = 14, CornerRadius = new CornerRadius(1), Background = Theme.Brush("Accent"), Opacity = session.Unread ? 1 : 0, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var tail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (session.Pinned) tail.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Foreground = Theme.Brush("Faint") });
        if (session.Waiting || session.Running) tail.Children.Add(StatusLead(session));
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = ProjectTile(session.Folder, 16);
        Grid.SetColumn(tile, 1);
        Grid.SetColumn(title, 2);
        Grid.SetColumn(tail, 3);
        row.Children.Add(bar);
        row.Children.Add(tile);
        row.Children.Add(title);
        row.Children.Add(tail);
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 9, 10, 9),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceHomeSession-{session.Id}");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, $"{name}\n{CodeSessionRows.Age(session.LastMessageAt, DateTimeOffset.Now)}");
        button.Click += (_, _) => OpenSession(session);
        WireRowMenu(button, session);
        return button;
    }
}
