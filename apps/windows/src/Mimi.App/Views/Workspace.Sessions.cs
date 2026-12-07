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
/// The session list in its second look and the controls both looks share. One filter (<see cref="sessionFilter"/>), one
/// grouping and one row model feed the compact list on the left and the full list in the middle (shown when no session
/// is open): the words, the quick chips, the grouping menu and the filter popup are the same state in two places.
/// The pure part (what matches, how it is grouped) is <see cref="CodeSessionRows"/>.
/// </summary>
internal sealed partial class Workspace
{
    private readonly TextBox fullSearch = new() { FontSize = 13, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly StackPanel fullRows = new() { Spacing = 4 };
    private readonly List<Action<SessionQuick>> chipPainters = [];
    private readonly List<Microsoft.UI.Xaml.Shapes.Ellipse> filterDots = [];
    private readonly List<Action> filterRefills = [];
    private SessionGrouping sessionGrouping = SessionGrouping.Folder;
    private Grid? fullList;
    private bool fullShown;
    private bool openCreated;

    /// <summary>The list opens as it was left: the quick choice and the grouping come from the saved layout.</summary>
    private void RestoreSessionChoices()
    {
        sessionFilter = new CodeSessionFilter().With(SessionChoices.Quick(layout.SessionQuick));
        sessionGrouping = SessionChoices.Grouping(layout.SessionGrouping);
    }

    // ---------- shared controls ----------

    private void PickQuick(SessionQuick quick)
    {
        if (sessionFilter.Quick == quick && layout.SessionQuick == SessionChoices.Id(quick)) return;
        sessionFilter = sessionFilter.With(quick);
        layout.SessionQuick = SessionChoices.Id(quick);
        save();
        FillSessions();
    }

    private void PickGrouping(SessionGrouping grouping)
    {
        sessionGrouping = grouping;
        layout.SessionGrouping = SessionChoices.Id(grouping);
        save();
        FillSessions();
    }

    /// <summary>The strip of quick choices (all / working / unread / archived): one of them is always on.</summary>
    private FrameworkElement QuickChips(string id)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var chips = new List<(ToggleButton Button, SessionQuick Quick)>();
        var painting = false;
        (SessionQuick Quick, string Label)[] options =
        [
            (SessionQuick.All, Loc.T("workspace.chip_all")),
            (SessionQuick.Working, Loc.T("workspace.chip_working")),
            (SessionQuick.Unread, Loc.T("workspace.chip_unread")),
            (SessionQuick.Archived, Loc.T("workspace.chip_archived")),
        ];
        foreach (var (quick, label) in options)
        {
            var chip = new ToggleButton
            {
                Content = label,
                FontSize = 11.5,
                MinHeight = 0,
                MinWidth = 0,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(0),
                IsChecked = sessionFilter.Quick == quick,
            };
            AutomationProperties.SetAutomationId(chip, $"{id}-{SessionChoices.Id(quick)}");
            // Checked, not Click: UI Automation toggles the button, and a programmatic toggle must pick too.
            chip.Checked += (_, _) =>
            {
                if (!painting) PickQuick(quick);
            };
            chip.Unchecked += (_, _) =>
            {
                // One of them is always on: clicking the chosen one again keeps it.
                if (!painting && sessionFilter.Quick == quick) chip.IsChecked = true;
            };
            chips.Add((chip, quick));
            strip.Children.Add(chip);
        }
        chipPainters.Add(current =>
        {
            painting = true;
            foreach (var (button, quick) in chips) button.IsChecked = quick == current;
            painting = false;
        });
        return new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>The "group by" button: folder, time or status. The choice is kept across app opens.</summary>
    private Button GroupButton(string id)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var item in GroupItems(id)) menu.Items.Add(item);
        };
        var button = SmallButton("", Loc.T("workspace.group_by"), id);
        button.Flyout = menu;
        return button;
    }

    private List<MenuFlyoutItem> GroupItems(string id)
    {
        (SessionGrouping Grouping, string Label)[] options =
        [
            (SessionGrouping.Folder, Loc.T("workspace.by_folder")),
            (SessionGrouping.Time, Loc.T("workspace.by_time")),
            (SessionGrouping.Status, Loc.T("workspace.by_status")),
        ];
        return options.Select(option =>
        {
            var item = new MenuFlyoutItem { Text = option.Label, Foreground = Theme.Brush("Ink"), Icon = Tick(option.Grouping == sessionGrouping) };
            AutomationProperties.SetAutomationId(item, $"{id}-{SessionChoices.Id(option.Grouping)}");
            item.Click += (_, _) => PickGrouping(option.Grouping);
            return item;
        }).ToList();
    }

    private static Button SmallButton(string glyph, string name, string id)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            Width = 28,
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = Theme.Brush("Muted"),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    /// <summary>The filter popup: folder, mode, model and how recent. Each choice applies at once.</summary>
    private Flyout FilterFlyout(string id)
    {
        var panel = new StackPanel { Spacing = 0, Padding = new Thickness(6, 4, 6, 8), Width = 280 };
        void Refill() => FillFilters(panel, id);
        filterRefills.Add(Refill);
        var flyout = new Flyout { FlyoutPresenterStyle = FlatPopup(), Placement = FlyoutPlacementMode.Bottom, Content = new ScrollViewer { Content = panel, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        flyout.Opening += (_, _) => Refill();
        return flyout;
    }

    private Button FiltersButton(string id)
    {
        var flyout = FilterFlyout(id);
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center, Visibility = sessionFilter.HasDetails ? Visibility.Visible : Visibility.Collapsed };
        filterDots.Add(dot);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = Loc.T("workspace.filters"), FontSize = 12 }, dot } };
        var button = new Button
        {
            Content = content,
            Height = 28,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 8, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = Theme.Brush("Muted"),
            Flyout = flyout,
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, Loc.T("workspace.filters"));
        return button;
    }

    private void SetDetail(Func<CodeSessionFilter, CodeSessionFilter> change)
    {
        sessionFilter = change(sessionFilter);
        FillSessions();
        foreach (var refill in filterRefills) refill();
    }

    private void FillFilters(StackPanel panel, string id)
    {
        panel.Children.Clear();
        if (board is null) return;
        var sessions = board.Sessions;

        panel.Children.Add(Heading(Loc.T("workspace.filter_folder")));
        panel.Children.Add(Row($"{id}-folder-all", sessionFilter.Folder is null, Loc.T("workspace.filter_all_folders"), null, () => SetDetail(filter => filter with { Folder = null })));
        var folders = CodeSessionRows.Folders(sessions);
        for (var i = 0; i < folders.Count; i++)
        {
            var (folder, name) = folders[i];
            var chosen = sessionFilter.Folder is { } now && string.Equals(CodeSessionRows.FolderKey(now), CodeSessionRows.FolderKey(folder), StringComparison.OrdinalIgnoreCase);
            panel.Children.Add(Row($"{id}-folder-{i}", chosen, name, null, () => SetDetail(filter => filter with { Folder = folder })));
        }

        panel.Children.Add(Heading(Loc.T("workspace.filter_mode")));
        panel.Children.Add(Row($"{id}-mode-all", sessionFilter.Mode is null, Loc.T("workspace.filter_all_modes"), null, () => SetDetail(filter => filter with { Mode = null })));
        foreach (var mode in ChatModes.All) panel.Children.Add(Row($"{id}-mode-{mode}", sessionFilter.Mode == mode, ModeLabel(mode), null, () => SetDetail(filter => filter with { Mode = mode })));

        var models = sessions.Select(session => session.Model).Where(model => model.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (models.Count > 0)
        {
            panel.Children.Add(Heading(Loc.T("workspace.filter_model")));
            panel.Children.Add(Row($"{id}-model-all", sessionFilter.Model is null, Loc.T("workspace.filter_all_models"), null, () => SetDetail(filter => filter with { Model = null })));
            for (var i = 0; i < models.Count; i++)
            {
                var model = models[i];
                panel.Children.Add(Row($"{id}-model-{i}", sessionFilter.Model == model, model, null, () => SetDetail(filter => filter with { Model = model })));
            }
        }

        panel.Children.Add(Heading(Loc.T("workspace.filter_time")));
        (SessionAge Age, string Label)[] ages =
        [
            (SessionAge.Any, Loc.T("workspace.filter_any_time")),
            (SessionAge.Today, Loc.T("workspace.filter_today")),
            (SessionAge.Week, Loc.T("workspace.filter_week")),
            (SessionAge.Month, Loc.T("workspace.filter_month")),
        ];
        foreach (var (age, label) in ages) panel.Children.Add(Row($"{id}-time-{age.ToString().ToLowerInvariant()}", sessionFilter.Within == age, label, null, () => SetDetail(filter => filter with { Within = age })));

        var clear = Ui.Button(Loc.T("workspace.filters_clear"), () => SetDetail(filter => filter.ClearDetails()), "ghost", $"{id}-clear");
        clear.Margin = new Thickness(6, 8, 6, 0);
        clear.IsEnabled = sessionFilter.HasDetails;
        panel.Children.Add(clear);
    }

    /// <summary>Everything is shown again: the words, the quick choice and the popup's choices.</summary>
    private void ClearAllFilters()
    {
        sessionFilter = new CodeSessionFilter();
        layout.SessionQuick = SessionChoices.Id(SessionQuick.All);
        save();
        if (sessionSearch.Text.Length > 0) sessionSearch.Text = "";
        if (fullSearch.Text.Length > 0) fullSearch.Text = "";
        FillSessions();
        foreach (var refill in filterRefills) refill();
    }

    private void PaintFilterState()
    {
        foreach (var paint in chipPainters) paint(sessionFilter.Quick);
        foreach (var dot in filterDots) dot.Visibility = sessionFilter.HasDetails ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What an empty list says: nothing yet, or nothing that fits the filters (with the way out).</summary>
    private FrameworkElement EmptyList()
    {
        if (board is null || !board.Loaded || board.Sessions.Count == 0 || sessionFilter.IsDefault)
            return Ui.Hint(Loc.T(board?.Loaded == true ? "workspace.sessions_empty" : "workspace.sessions_offline"), "Faint");
        var none = Ui.Hint(Loc.T("workspace.sessions_none"), "Faint");
        none.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(none, "WorkspaceSessionsNone");
        var clear = Ui.Button(Loc.T("workspace.filters_clear"), ClearAllFilters, "", "WorkspaceSessionsClear");
        var box = new StackPanel { Spacing = 8, Margin = new Thickness(8, 10, 8, 0), HorizontalAlignment = HorizontalAlignment.Left };
        box.Children.Add(none);
        box.Children.Add(clear);
        return box;
    }

    // ---------- the full list (middle, when no session is open) ----------

    private FrameworkElement BuildFullList()
    {
        var title = new TextBlock { Text = Loc.T("workspace.full_title"), FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(title, "WorkspaceFullTitle");
        var add = Ui.Button($"+ {Loc.T("workspace.sessions_new")}", NewSession, "pri", "WorkspaceFullNew");
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        head.Children.Add(title);
        head.Children.Add(add);

        var hint = Ui.Hint(Loc.T("workspace.full_hint", ("folder", FolderName(root))), "Faint");
        hint.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(hint, "WorkspaceFullHint");

        fullSearch.PlaceholderText = Loc.T("workspace.sessions_search");
        fullSearch.Foreground = Theme.Brush("Ink");
        AutomationProperties.SetAutomationId(fullSearch, "WorkspaceFullSearch");
        AutomationProperties.SetName(fullSearch, Loc.T("workspace.sessions_search"));
        fullSearch.TextChanged += (_, _) =>
        {
            if (sessionFilter.Text == fullSearch.Text) return;
            sessionFilter = sessionFilter with { Text = fullSearch.Text };
            if (sessionSearch.Text != fullSearch.Text) sessionSearch.Text = fullSearch.Text;
            FillSessions();
        };
        var searchBox = new Border
        {
            Child = fullSearch,
            Background = Theme.Brush("Raised"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6, 2, 6, 2),
        };
        var tools = new Grid { ColumnSpacing = 4 };
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var filters = FiltersButton("WorkspaceFullFilters");
        var group = GroupButton("WorkspaceFullGroup");
        Grid.SetColumn(filters, 1);
        Grid.SetColumn(group, 2);
        tools.Children.Add(searchBox);
        tools.Children.Add(filters);
        tools.Children.Add(group);

        var chips = QuickChips("WorkspaceFullChip");
        var top = new StackPanel { Spacing = 10, Padding = new Thickness(18, 18, 18, 8), Children = { head, hint, tools, chips } };
        var list = new ScrollViewer { Content = new Border { Child = fullRows, Padding = new Thickness(18, 4, 18, 18) }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        Grid.SetRow(list, 1);
        var inner = new Grid { MaxWidth = 860 };
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inner.Children.Add(top);
        inner.Children.Add(list);
        fullList = new Grid { Visibility = Visibility.Collapsed, Background = Theme.Brush("Panel") };
        AutomationProperties.SetAutomationId(fullList, "WorkspaceFullList");
        fullList.Children.Add(inner);
        return fullList;
    }

    /// <summary>The full list stands in the middle while no session is open and the core has some; the hint covers the rest.</summary>
    private void UpdateFull()
    {
        if (fullList is null || code is null) return;
        var show = code.Timeline is null && board is { Loaded: true, Sessions.Count: > 0 };
        if (code.Timeline is null) timelineHint.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        fullList.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show == fullShown) return;
        fullShown = show;
        if (show) FillSessions();
    }

    private void FillFull(IReadOnlyList<CodeSessionRow> rows)
    {
        fullRows.Children.Clear();
        if (!fullShown) return;
        if (rows.Count == 0)
        {
            fullRows.Children.Add(EmptyList());
            return;
        }
        foreach (var row in rows)
        {
            if (row.IsHeader)
            {
                var head = Heading(row.Header!);
                head.Margin = new Thickness(4, 12, 4, 2);
                fullRows.Children.Add(head);
                continue;
            }
            fullRows.Children.Add(FullRow(row.Session!, row.Depth));
        }
    }

    private Button FullRow(CodeSessionView session, int depth)
    {
        var name = session.Title.Length > 0 ? session.Title : Loc.T("workspace.session_untitled");
        var lead = StatusLead(session);
        var title = new TextBlock { Text = name, FontSize = 13.5, FontWeight = session.Unread ? FontWeights.Bold : FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis };
        var where = new TextBlock { Text = FolderName(session.Folder), FontSize = 12, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, where } };
        var mode = Ui.Pill(ModeLabel(session.Mode));
        var age = new TextBlock { Text = CodeSessionRows.Age(session.LastMessageAt, DateTimeOffset.Now), FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Right };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(mode, 2);
        Grid.SetColumn(age, 4);
        row.Children.Add(lead);
        row.Children.Add(text);
        row.Children.Add(mode);
        row.Children.Add(age);
        if (session.Pinned)
        {
            var pin = new FontIcon { Glyph = "", FontSize = 11, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pin, 3);
            row.Children.Add(pin);
        }
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Theme.Brush("Raised"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14 + depth * 22, 10, 14, 10),
            CornerRadius = new CornerRadius(10),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceFullSession-{session.Id}");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, session.Folder);
        button.Click += (_, _) => OpenSession(session);
        WireRowMenu(button, session);
        return button;
    }

    /// <summary>The dot at the head of a row: a ring while the session works, a dot while it has something unread.</summary>
    private static Grid StatusLead(CodeSessionView session)
    {
        var lead = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        if (session.Waiting)
        {
            // The agent cannot go on until the user answers: a warm dot that does not spin, so it is not mistaken for work.
            lead.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 9, Height = 9, Fill = Theme.Brush("Warn"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            ToolTipService.SetToolTip(lead, Loc.T("workspace.status_waiting"));
        }
        else if (session.Running) lead.Children.Add(new ProgressRing { IsActive = true, Width = 12, Height = 12, Foreground = Theme.Brush("Accent") });
        else if (session.Unread) lead.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Theme.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return lead;
    }

    // ---------- the row menu (right-click) ----------

    /// <summary>The menu of one row. It is built when it opens, from the session as the board has it then.</summary>
    private MenuFlyout RowMenu(CodeSessionView row)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)) };
        // A context flyout with nothing in it is not shown at all, so it never gets to open: the real items replace this one.
        menu.Items.Add(new MenuFlyoutItem { Text = "…", IsEnabled = false });
        menu.Opening += (_, _) => FillRowMenu(menu, row.Id);
        return menu;
    }

    /// <summary>
    /// The row's menu opens from the keyboard (the menu key, Shift+F10) through the context flyout, and from a right-click
    /// here: on a button the framework does not open it for the mouse, so the right-tap shows it at the pointer.
    /// </summary>
    private void WireRowMenu(Button button, CodeSessionView session)
    {
        var menu = RowMenu(session);
        button.ContextFlyout = menu;
        button.RightTapped += (_, e) =>
        {
            var at = e.GetPosition(button);
            // Shown after the release of the button has been dealt with: shown inside it, the flyout closes again at once.
            DispatcherQueue.TryEnqueue(() => menu.ShowAt(button, new FlyoutShowOptions { Position = at }));
            e.Handled = true;
        };
    }

    private void FillRowMenu(MenuFlyout menu, long id)
    {
        menu.Items.Clear();
        if (board?.Get(id) is not { } session) return;

        MenuFlyoutItem Item(string text, string key, Action act)
        {
            var item = new MenuFlyoutItem { Text = text, Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(item, $"WorkspaceRowMenu-{key}");
            item.Click += (_, _) => act();
            return item;
        }

        menu.Items.Add(Item(Loc.T(session.Pinned ? "workspace.menu_unpin" : "workspace.menu_pin"), "pin", () => board.Pin(id, !session.Pinned)));
        menu.Items.Add(Item(Loc.T("workspace.menu_unread"), "unread", () => board.MarkUnread(id)));
        menu.Items.Add(Item(Loc.T("workspace.menu_rename"), "rename", () => _ = RenameSession(session)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Loc.T("workspace.menu_new_child"), "child", () => NewChild(session)));
        menu.Items.Add(Item(Loc.T("workspace.menu_fork"), "fork", () => ForkSession(session)));

        menu.Items.Add(SectionMenu(session, "WorkspaceRowMenu-section"));
        menu.Items.Add(MoveMenu(session, "WorkspaceRowMenu-move"));
        if (session.ParentId is not null) menu.Items.Add(Item(Loc.T("workspace.menu_top_level"), "top", () => board.Nest(id, null)));

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Loc.T(session.Archived ? "workspace.menu_unarchive" : "workspace.menu_archive"), "archive", () =>
        {
            board.Archive(id, !session.Archived);
            if (!session.Archived && code?.OpenId == id) code.Close();
            PaintChat();
        }));
        var delete = Item(Loc.T("workspace.menu_delete"), "delete", () => _ = DeleteSession(session));
        delete.Foreground = Theme.Brush("Bad");
        menu.Items.Add(delete);
    }

    /// <summary>"Move under": the sessions of the same folder this one may go beneath, each an item named <c>{id}-{session id}</c>.</summary>
    private MenuFlyoutSubItem MoveMenu(CodeSessionView session, string id)
    {
        var move = new MenuFlyoutSubItem { Text = Loc.T("workspace.menu_move_under"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(move, id);
        var targets = NestTargets(session);
        if (targets.Count == 0) move.Items.Add(new MenuFlyoutItem { Text = Loc.T("workspace.menu_no_targets"), IsEnabled = false });
        foreach (var target in targets)
        {
            var item = new MenuFlyoutItem { Text = target.Title.Length > 0 ? target.Title : Loc.T("workspace.session_untitled"), Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(item, $"{id}-{target.Id}");
            var parent = target.Id;
            item.Click += (_, _) => board?.Nest(session.Id, parent);
            move.Items.Add(item);
        }
        return move;
    }

    /// <summary>The sessions this one may go under: the other live sessions of its folder that are not below it already (a loop is never offered).</summary>
    private List<CodeSessionView> NestTargets(CodeSessionView session)
    {
        if (board is null) return [];
        var all = board.Sessions;
        var key = CodeSessionRows.FolderKey(session.Folder);
        bool Below(CodeSessionView other)
        {
            var seen = 0;
            for (var at = other; at is not null && seen++ < all.Count; at = at.ParentId is { } parent ? board.Get(parent) : null)
                if (at.Id == session.Id) return true;
            return false;
        }
        return all
            .Where(other => other.Id != session.Id && !other.Archived && other.Id != session.ParentId
                && string.Equals(CodeSessionRows.FolderKey(other.Folder), key, StringComparison.OrdinalIgnoreCase) && !Below(other))
            .OrderByDescending(other => other.LastMessageAt, StringComparer.Ordinal)
            .Take(12)
            .ToList();
    }

    /// <summary>A session of its own under this one, in the same folder and with the same mode, model and effort (bypass is never inherited: it needs its own yes).</summary>
    private void NewChild(CodeSessionView parent)
    {
        if (board is null) return;
        openCreated = true;
        var mode = parent.Mode == ChatModes.Bypass ? ChatModes.Build : parent.Mode;
        board.Create(parent.Folder, mode: mode, model: parent.Model.Length > 0 ? parent.Model : null, effort: parent.Effort.Length > 0 ? parent.Effort : null, parentId: parent.Id);
    }

    // ---------- opening a session of another folder ----------

    private bool FolderDiffers(CodeSessionView session) =>
        !string.Equals(CodeSessionRows.FolderKey(session.Folder), CodeSessionRows.FolderKey(root), StringComparison.OrdinalIgnoreCase) && Directory.Exists(session.Folder);

    /// <summary>The files, changes and terminal would move to the session's folder: ask first. No means the chat opens and the folder stays.</summary>
    private async Task<bool> AskSwitchFolder(CodeSessionView session)
    {
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.switch_title"),
            Content = new TextBlock { Text = Loc.T("workspace.switch_text", ("folder", session.Folder), ("current", root)), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = Loc.T("workspace.switch_yes"),
            CloseButtonText = Loc.T("workspace.switch_no"),
            DefaultButton = ContentDialogButton.Primary,
        };
        try
        {
            return await ask.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception)
        {
            // Another dialog is open: the chat opens, the folder stays.
            return false;
        }
    }
}
