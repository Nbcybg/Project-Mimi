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
/// The list on the left: New, Search and More on top, then the user's own sections and the project folders, each a
/// heading that folds, with one quiet line per session. The grouping and folding rules are <see cref="CodeSessionRows"/>.
/// </summary>
internal sealed partial class Workspace
{
    private Border? searchHolder;
    private Grid? filteringLine;
    private TextBlock filteringText = new();

    private Border BuildSessionsZone()
    {
        RestoreSessionChoices();

        var add = NavRow("", Loc.T("workspace.sessions_new"), "WorkspaceNewSession");
        add.Click += (_, _) => NewSession();
        var find = NavRow("", Loc.T("workspace.nav_search"), "WorkspaceSessionsFind");
        find.Click += (_, _) => ToggleSearch();
        var more = NavRow("", Loc.T("workspace.nav_more"), "WorkspaceSessionsMore");
        more.Flyout = MoreMenu(more);

        sessionSearch.PlaceholderText = Loc.T("workspace.sessions_search");
        sessionSearch.Foreground = Theme.Brush("Ink");
        AutomationProperties.SetAutomationId(sessionSearch, "WorkspaceSessionsSearch");
        AutomationProperties.SetName(sessionSearch, Loc.T("workspace.sessions_search"));
        sessionSearch.TextChanged += (_, _) =>
        {
            if (sessionFilter.Text == sessionSearch.Text) return;
            sessionFilter = sessionFilter with { Text = sessionSearch.Text };
            FillSessions();
        };
        sessionSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape) return;
            ToggleSearch();
            e.Handled = true;
        };
        searchHolder = new Border { Child = sessionSearch, Margin = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };

        // A filter that hides sessions says so here, with the way out: otherwise they seem to be gone.
        filteringText = new TextBlock { FontSize = 11.5, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var clear = SmallButton("", Loc.T("workspace.filters_clear"), "WorkspaceSessionsUnfilter");
        clear.Click += (_, _) => ClearAllFilters();
        filteringLine = new Grid { Margin = new Thickness(16, 2, 6, 0), Visibility = Visibility.Collapsed };
        filteringLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filteringLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(clear, 1);
        filteringLine.Children.Add(filteringText);
        filteringLine.Children.Add(clear);

        var top = new StackPanel { Padding = new Thickness(0, 6, 0, 4), Children = { new StackPanel { Padding = new Thickness(6, 0, 6, 0), Children = { add, find, more } }, searchHolder, filteringLine } };
        var list = new ScrollViewer { Content = sessionRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 4, 6, 8) };
        Grid.SetRow(list, 1);
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(top);
        body.Children.Add(list);
        var zone = new Border { Child = body, Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0) };
        AutomationProperties.SetAutomationId(zone, "WorkspaceSessions");
        AutomationProperties.SetName(zone, Loc.T("workspace.zone_sessions"));
        return zone;
    }

    private static Button NavRow(string glyph, string label, string id)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new FontIcon { Glyph = glyph, FontSize = 13 }, new TextBlock { Text = label, FontSize = 13 } } };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Foreground = Theme.Brush("Ink"),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        return button;
    }

    private void ToggleSearch()
    {
        if (searchHolder is null) return;
        if (searchHolder.Visibility == Visibility.Visible)
        {
            sessionSearch.Text = "";
            searchHolder.Visibility = Visibility.Collapsed;
            return;
        }
        searchHolder.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => sessionSearch.Focus(FocusState.Programmatic));
    }

    private static string QuickLabel(SessionQuick quick) => quick switch
    {
        SessionQuick.Working => Loc.T("workspace.chip_working"),
        SessionQuick.Unread => Loc.T("workspace.chip_unread"),
        SessionQuick.Archived => Loc.T("workspace.chip_archived"),
        _ => Loc.T("workspace.chip_all"),
    };

    /// <summary>"More": which sessions show, how they are grouped, and the filter popup.</summary>
    private MenuFlyout MoreMenu(Button anchor)
    {
        var filters = FilterFlyout("WorkspaceSessionsFilters");
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Bottom };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var show = new MenuFlyoutSubItem { Text = Loc.T("workspace.show"), Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(show, "WorkspaceSessionsShow");
            foreach (var quick in new[] { SessionQuick.All, SessionQuick.Working, SessionQuick.Unread, SessionQuick.Archived })
            {
                var item = new MenuFlyoutItem { Text = QuickLabel(quick), Foreground = Theme.Brush("Ink"), Icon = Tick(sessionFilter.Quick == quick) };
                AutomationProperties.SetAutomationId(item, $"WorkspaceSessionsChip-{SessionChoices.Id(quick)}");
                item.Click += (_, _) => PickQuick(quick);
                show.Items.Add(item);
            }
            menu.Items.Add(show);

            var group = new MenuFlyoutSubItem { Text = Loc.T("workspace.group_by"), Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(group, "WorkspaceSessionsGroup");
            foreach (var item in GroupItems("WorkspaceSessionsGroup")) group.Items.Add(item);
            menu.Items.Add(group);

            var filter = new MenuFlyoutItem { Text = Loc.T("workspace.filters"), Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(filter, "WorkspaceSessionsFilters");
            // Shown once the menu has closed: opened inside the click, it closes together with it.
            filter.Click += (_, _) => DispatcherQueue.TryEnqueue(() => filters.ShowAt(anchor));
            menu.Items.Add(filter);
        };
        // A flyout with nothing in it is not shown at all, so it never gets to open: the real items replace this one.
        menu.Items.Add(new MenuFlyoutItem { Text = "…", IsEnabled = false });
        return menu;
    }

    private void FillSessions()
    {
        sessionRows.Children.Clear();
        if (board is null) return;
        var rows = CodeSessionRows.Build(board.Sessions, sessionFilter, sessionGrouping);
        PaintRailState();
        if (rows.Count == 0) sessionRows.Children.Add(EmptyList());
        // While searching, a folded group opens: a match must not hide behind its heading.
        var folded = sessionFilter.Text.Trim().Length > 0 ? [] : layout.CollapsedGroups;
        foreach (var row in CodeSessionRows.Fold(rows, folded))
            sessionRows.Children.Add(row.IsHeader ? GroupRow(row) : SessionRow(row));
        FillHome();
    }

    private void PaintRailState()
    {
        if (searchHolder is not null && sessionFilter.Text.Length > 0) searchHolder.Visibility = Visibility.Visible;
        if (filteringLine is null) return;
        var parts = new List<string>();
        if (sessionFilter.Quick != SessionQuick.All) parts.Add(QuickLabel(sessionFilter.Quick));
        if (sessionFilter.HasDetails) parts.Add(Loc.T("workspace.filters"));
        filteringText.Text = string.Join(" · ", parts);
        filteringLine.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleGroup(string key)
    {
        if (!layout.CollapsedGroups.Remove(key)) layout.CollapsedGroups.Add(key);
        save();
        FillSessions();
    }

    /// <summary>A heading that folds its group; the user's own section also has a "⋯" to rename or remove it.</summary>
    private FrameworkElement GroupRow(CodeSessionRow row)
    {
        var name = new TextBlock { Text = row.Header, FontSize = 12, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 170 };
        var chevron = new FontIcon { Glyph = row.Collapsed ? "" : "", FontSize = 9, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name, chevron } };
        // A folded group still says when something inside needs a look.
        if (row.Signal is { } hidden) content.Children.Add(StatusLead(hidden));
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 30, 4),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceGroup-{row.Key}");
        AutomationProperties.SetName(button, row.Header!);
        if (row.Folder is { Length: > 0 } folder) ToolTipService.SetToolTip(button, folder);
        var key = row.Key;
        button.Click += (_, _) => ToggleGroup(key);
        var line = new Grid { Margin = new Thickness(0, 10, 0, 1), Children = { button } };
        if (row.Section is not { } section) return line;

        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)) };
        MenuFlyoutItem Item(string text, string id, Action act)
        {
            var item = new MenuFlyoutItem { Text = text, Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) => act();
            return item;
        }
        menu.Items.Add(Item(Loc.T("workspace.section_rename"), "WorkspaceSectionMenu-rename", () => _ = RenameSection(section)));
        menu.Items.Add(Item(Loc.T("workspace.section_remove"), "WorkspaceSectionMenu-remove", () => MoveSection(section, "")));
        var more = HoverMore(line, $"WorkspaceSectionMore-{section}", menu, null);
        button.ContextFlyout = menu;
        line.Children.Add(more);
        return line;
    }

    /// <summary>The "⋯" at the end of a line: it shows while the pointer or the keyboard is on the line, and stands in for <paramref name="tail"/>.</summary>
    private static Button HoverMore(Grid line, string id, MenuFlyout menu, UIElement? tail)
    {
        var more = SmallButton("", Loc.T("workspace.menu_row"), id);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Center;
        more.Height = 24;
        more.Opacity = 0;
        more.Flyout = menu;
        var over = false;
        var focused = false;
        var open = false;
        void Paint()
        {
            var show = over || focused || open;
            more.Opacity = show ? 1 : 0;
            if (tail is not null) tail.Opacity = show ? 0 : 1;
        }
        line.PointerEntered += (_, _) => { over = true; Paint(); };
        line.PointerExited += (_, _) => { over = false; Paint(); };
        more.GotFocus += (_, _) => { focused = true; Paint(); };
        more.LostFocus += (_, _) => { focused = false; Paint(); };
        menu.Opened += (_, _) => { open = true; Paint(); };
        menu.Closed += (_, _) => { open = false; Paint(); };
        return more;
    }

    private FrameworkElement SessionRow(CodeSessionRow entry)
    {
        var session = entry.Session!;
        var depth = entry.Depth;
        var open = code?.OpenId == session.Id;
        var name = session.Title.Length > 0 ? session.Title : Loc.T("workspace.session_untitled");
        var text = new TextBlock { Text = name, FontSize = 13, Foreground = Theme.Brush("Ink"), FontWeight = session.Unread ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var tail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (session.Pinned) tail.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Foreground = Theme.Brush("Faint") });
        if (session.Waiting || session.Running || session.Unread) tail.Children.Add(StatusLead(session));
        // A folded session still says when something under it needs a look.
        else if (entry.Signal is { } hidden) tail.Children.Add(StatusLead(hidden));
        var row = new Grid { ColumnSpacing = 8, MinHeight = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(tail, 1);
        row.Children.Add(text);
        row.Children.Add(tail);
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = open ? Theme.Brush("Raised") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8 + depth * 14 + (entry.HasChildren ? 18 : 0), 6, 8, 6),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceSession-{session.Id}");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, $"{name}\n{session.Folder} · {CodeSessionRows.Age(session.LastMessageAt, DateTimeOffset.Now)}");
        button.Click += (_, _) => OpenSession(session);
        WireRowMenu(button, session);
        var line = new Grid { Children = { button } };
        line.Children.Add(HoverMore(line, $"WorkspaceSessionMore-{session.Id}", RowMenu(session), tail));
        if (!entry.HasChildren) return line;
        var fold = SmallButton(entry.Collapsed ? "\uE76C" : "\uE70D", Loc.T(entry.Collapsed ? "workspace.nest_show" : "workspace.nest_hide"), $"WorkspaceNestToggle-{session.Id}");
        ((FontIcon)fold.Content).FontSize = 9;
        fold.Width = 18;
        fold.Height = 24;
        fold.HorizontalAlignment = HorizontalAlignment.Left;
        fold.VerticalAlignment = VerticalAlignment.Center;
        fold.Margin = new Thickness(4 + depth * 14, 0, 0, 0);
        var key = entry.Key;
        fold.Click += (_, _) => ToggleGroup(key);
        line.Children.Add(fold);
        return line;
    }

    // ---------- sections ----------

    /// <summary>"Move to section": the sections there are, a new one, and out of the one it is in.</summary>
    private MenuFlyoutSubItem SectionMenu(CodeSessionView session, string id)
    {
        var move = new MenuFlyoutSubItem { Text = Loc.T("workspace.menu_section"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(move, id);
        var names = CodeSessionRows.Sections(board?.Sessions ?? []);
        for (var i = 0; i < names.Count; i++)
        {
            var section = names[i];
            var item = new MenuFlyoutItem { Text = section, Foreground = Theme.Brush("Ink"), Icon = Tick(section == session.Section) };
            AutomationProperties.SetAutomationId(item, $"{id}-{i}");
            item.Click += (_, _) => board?.SetSection(session.Id, section);
            move.Items.Add(item);
        }
        if (names.Count > 0) move.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = Loc.T("workspace.menu_section_new"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(add, $"{id}-new");
        add.Click += (_, _) => _ = NewSection(session.Id);
        move.Items.Add(add);
        if (session.Section.Length > 0)
        {
            var none = new MenuFlyoutItem { Text = Loc.T("workspace.menu_section_none"), Foreground = Theme.Brush("Ink") };
            AutomationProperties.SetAutomationId(none, $"{id}-none");
            none.Click += (_, _) => board?.SetSection(session.Id, "");
            move.Items.Add(none);
        }
        return move;
    }

    private async Task<string?> AskSectionName(string initial)
    {
        var box = new TextBox { Text = initial, SelectionStart = 0, SelectionLength = initial.Length, MaxLength = 60 };
        AutomationProperties.SetAutomationId(box, "WorkspaceSectionBox");
        var ask = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T("workspace.section_title"),
            Content = box,
            PrimaryButtonText = Loc.T("common.save"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await ask.ShowAsync() == ContentDialogResult.Primary && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    private async Task NewSection(long sessionId)
    {
        if (await AskSectionName("") is { } name) board?.SetSection(sessionId, name);
    }

    private async Task RenameSection(string section)
    {
        if (await AskSectionName(section) is { } name && name != section) MoveSection(section, name);
    }

    /// <summary>Every session of a section (the archived ones too) moves to <paramref name="to"/>; '' takes them out.</summary>
    private void MoveSection(string section, string to)
    {
        if (board is null) return;
        foreach (var session in board.Sessions.Where(session => session.Section == section).ToList()) board.SetSection(session.Id, to);
        if (to.Length > 0 && layout.CollapsedGroups.Remove(CodeSessionRows.SectionKey(section)))
        {
            layout.CollapsedGroups.Add(CodeSessionRows.SectionKey(to));
            save();
        }
    }
}
