using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.Core;
using Mimi.Core.Hub;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// A management page of the web client (Agent, Hub, Workflow, Overseer, Mimi's settings) done natively:
/// tabs across the top like the web's, each tab a stack of lists (<see cref="EntityDef"/>); an item opens
/// in a form, and its actions (run, test, connect, upload…) sit under the form.
/// </summary>
public sealed partial class ManagePage : UserControl
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly MimiSession session;
    private readonly Lookups lookups;
    private readonly Func<nint> window;
    private readonly IReadOnlyList<PageTab> tabs;
    private readonly Dictionary<string, (FrameworkElement View, List<EntityList> Lists)> built = [];
    // The web's tab row wraps on a narrow window; the Hub has ten tabs and a scroller hid half of them.
    private readonly WrapPanel tabBar = new() { Margin = new Thickness(10, 6, 10, 4), HorizontalSpacing = 4, VerticalSpacing = 4 };
    private readonly ContentControl body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Dictionary<string, List<FrameworkElement>> extras = [];
    private PageTab current;
    private bool dialogOpen;
    // Menu mode (Settings, as the web's): a list of cards, one per tab; a card opens its page, Back returns to the list.
    private readonly bool menu;
    private bool inMenu = true;
    private FrameworkElement? menuView;

    /// <summary>The line under the menu's title (versions of the app and the server); asked each time the menu is drawn.</summary>
    public Func<string>? MenuLead { get; set; }

    /// <summary>The menu's two buttons: Credits and the setup wizard (the web's settings head).</summary>
    public (Action Credits, Action Setup)? MenuActions { get; set; }

    /// <summary>Menu mode: one step back (from a page to the list). False when there is no step left, so the window goes on.</summary>
    public bool Back()
    {
        if (!menu || inMenu) return false;
        ShowMenu();
        return true;
    }

    /// <summary>A native section shown above the lists of a tab (account, this computer, the look of the app).</summary>
    public void AddSection(string tabKey, FrameworkElement section)
    {
        if (!extras.TryGetValue(tabKey, out var list)) extras[tabKey] = list = [];
        list.Add(section);
    }

    private readonly Dictionary<string, List<FrameworkElement>> extrasBelow = [];

    /// <summary>A native section shown under the lists of a tab (the web puts the link to the Hub's accounts last).</summary>
    public void AddSectionBelow(string tabKey, FrameworkElement section)
    {
        if (!extrasBelow.TryGetValue(tabKey, out var list)) extrasBelow[tabKey] = list = [];
        list.Add(section);
    }

    /// <summary>Where the 3D preview keeps the models and motions it fetched (the app's cache folder).</summary>
    public string ModelCache { get; set; } = Path.Combine(Path.GetTempPath(), "Mimi", "models");

    /// <summary>Opens an item (or a new one: row null) somewhere else than the form (the workflow editor); true = handled.</summary>
    public Func<EntityDef, EntityRow?, bool>? Opener { get; set; }

    /// <summary>Asks the open tab's lists again.</summary>
    public void Refresh() => Reload();

    /// <summary>Opens a tab by its key (menu mode: an empty key is the list of cards).</summary>
    public void SelectKey(string key)
    {
        if (menu && key.Length == 0)
        {
            ShowMenu();
            return;
        }
        if (tabs.FirstOrDefault(tab => tab.Key == key) is { } tab)
        {
            current = tab;
            inMenu = false;
        }
        Showing();
    }

    public ManagePage(MimiSession session, Lookups lookups, Func<nint> window, IReadOnlyList<PageTab> tabs, string id, bool menu = false)
    {
        this.session = session;
        this.lookups = lookups;
        this.window = window;
        this.tabs = tabs;
        this.menu = menu;
        current = tabs[0];
        AutomationProperties.SetAutomationId(this, id);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // Without a connection the server-driven lists sit still and saving waits: say so on the page, never a dead screen.
        var offlineText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Services.Theme.Brush("Warn") };
        var offline = new Border
        {
            Child = offlineText,
            Background = Services.Theme.Brush("WarnTint"),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(10, 6, 10, 0),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(offline, $"{id}-offline");
        Grid.SetRow(offline, 0);
        root.Children.Add(offline);
        void PaintOffline(Mimi.Core.Net.SocketState state)
        {
            var text = state switch
            {
                Mimi.Core.Net.SocketState.Online => "",
                Mimi.Core.Net.SocketState.Connecting => "กำลังเชื่อมต่อเซิร์ฟเวอร์… รายการจากเซิร์ฟเวอร์จะแสดงเมื่อเชื่อมต่อได้ และการกดบันทึกจะถูกส่งเมื่อกลับมาเชื่อมต่อ",
                Mimi.Core.Net.SocketState.Offline => "หลุดการเชื่อมต่อจากเซิร์ฟเวอร์ — รายการจากเซิร์ฟเวอร์จะแสดงเมื่อเชื่อมต่อได้ และการกดบันทึกจะถูกส่งเมื่อกลับมาเชื่อมต่อ",
                Mimi.Core.Net.SocketState.RateLimited => "เชื่อมต่อถูกระงับชั่วคราว (ใส่รหัสผิดหลายครั้ง) — รอสักครู่แล้วจะลองใหม่เอง",
                Mimi.Core.Net.SocketState.AppTooOld => "เซิร์ฟเวอร์ต้องการแอปเวอร์ชันใหม่กว่านี้ — อัปเดต Mimi ก่อนจึงใช้หน้านี้ได้",
                Mimi.Core.Net.SocketState.SignedOut => "โทเค็นหมดอายุ — เข้าสู่ระบบใหม่จึงจะใช้รายการจากเซิร์ฟเวอร์ได้",
                _ => "ยังไม่ได้เชื่อมต่อเซิร์ฟเวอร์ — หัวข้อที่ต้องใช้เซิร์ฟเวอร์จะแสดงเมื่อเข้าสู่ระบบ",
            };
            offlineText.Text = text;
            offline.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (tabs.Count > 1 && !menu)
        {
            foreach (var tab in tabs)
            {
                var button = new ToggleButton { Content = tab.Label, Tag = tab, Style = (Style)Application.Current.Resources["MimiPill"] };
                ToolTipService.SetToolTip(button, tab.Lead);
                AutomationProperties.SetAutomationId(button, $"tab-{tab.Key}");
                // Checked, not Click: UI Automation toggles too. The tab on screen stays checked.
                button.Checked += (_, _) =>
                {
                    if (!ReferenceEquals(current, button.Tag)) Select((PageTab)button.Tag);
                };
                button.Unchecked += (_, _) =>
                {
                    if (ReferenceEquals(current, button.Tag)) button.IsChecked = true;
                };
                tabBar.Children.Add(button);
            }
            Grid.SetRow(tabBar, 1);
            root.Children.Add(tabBar);
        }
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        Content = root;
        PaintOffline(session.State);
        session.StateChanged += state =>
        {
            PaintOffline(state);
            if (state is Mimi.Core.Net.SocketState.Online && Visibility == Visibility.Visible) Reload();
        };
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The page came on screen: show the tab and ask for its lists.</summary>
    public void Showing()
    {
        if (menu && inMenu) ShowMenu();
        else Select(current);
    }

    /// <summary>The list of cards (menu mode): one per tab, with what is in it.</summary>
    private void ShowMenu()
    {
        inMenu = true;
        lookups.Refresh();
        var stack = new StackPanel { Spacing = 8, Padding = new Thickness(12, 8, 12, 24) };
        var lead = MenuLead?.Invoke() ?? "";
        stack.Children.Add(new TextBlock { Text = $"เลือกหัวข้อที่จะตั้งค่า{(lead.Length > 0 ? $" · {lead}" : "")}", FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
        if (MenuActions is { } actions)
        {
            stack.Children.Add(Ui.Row(6,
                Ui.Button("Credits", actions.Credits, "ghost", "settings-credits", "ดูเครดิตของ Mimi และทีมงาน"),
                Ui.Button("ตัวช่วยตั้งค่า", actions.Setup, "ghost", "settings-setup", "เปิดตัวช่วยตั้งค่าเริ่มต้นอีกครั้ง")));
        }
        foreach (var tab in tabs)
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = tab.Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Foreground = Brush("MimiInkBrush"), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = tab.Lead, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(text);
            var chevron = new TextBlock { Text = "›", FontSize = 22, Foreground = Brush("MimiFaintBrush"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 1);
            row.Children.Add(chevron);
            var card = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(14, 10, 12, 10),
                CornerRadius = new CornerRadius(12),
                Background = Brush("MimiPanelBrush"),
                BorderBrush = Brush("MimiLineBrush"),
                BorderThickness = new Thickness(1),
                Tag = tab,
            };
            AutomationProperties.SetAutomationId(card, $"setcard-{tab.Key}");
            AutomationProperties.SetName(card, tab.Label);
            card.Click += (_, _) => Select(tab);
            stack.Children.Add(card);
        }
        menuView = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Content = menuView;
    }

    public void Select(PageTab tab)
    {
        current = tab;
        inMenu = false;
        lookups.Refresh();
        foreach (var button in tabBar.Children.OfType<ToggleButton>()) button.IsChecked = ReferenceEquals(button.Tag, tab);
        if (!built.TryGetValue(tab.Key, out var page))
        {
            page = Build(tab);
            built[tab.Key] = page;
        }
        body.Content = page.View;
        Reload();
    }

    private void Reload()
    {
        if (!built.TryGetValue(current.Key, out var page)) return;
        // One question per frame type: several lists may come from the same reply.
        foreach (var load in page.Lists.Select(list => list.Def.Load).Where(load => load is not null).Distinct()) session.Send(load!);
    }

    private (FrameworkElement, List<EntityList>) Build(PageTab tab)
    {
        var stack = new StackPanel { Spacing = 18, Padding = new Thickness(12, 6, 12, 24) };
        if (menu)
        {
            // A page of the menu: its name and what it is for, as the web's settings head.
            var title = new StackPanel { Spacing = 2 };
            title.Children.Add(new TextBlock { Text = tab.Label, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), TextWrapping = TextWrapping.Wrap });
            title.Children.Add(new TextBlock { Text = tab.Lead, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
            AutomationProperties.SetAutomationId(title, "page-title");
            stack.Children.Add(title);
        }
        else if (tabs.Count > 1 || tab.Lists.Count > 1) stack.Children.Add(new TextBlock { Text = tab.Lead, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
        var saidAlready = menu || tabs.Count > 1 || tab.Lists.Count > 1 ? tab.Lead : null;
        if (extras.TryGetValue(tab.Key, out var sections))
        {
            foreach (var section in sections) stack.Children.Add(section);
        }
        var lists = new List<EntityList>();
        foreach (var def in tab.Lists)
        {
            // 2FA and the password belong to the accounts gateway: a core opened with its token has neither (the web shows them only then).
            if (def.Key == "account" && session.Username.Length == 0) continue;
            var list = new EntityList(session, def);
            lists.Add(list);
            stack.Children.Add(ListView(list, showLead: def.Lead != saidAlready && (menu ? tab.Lists.Count > 1 : tab.Lists.Count > 1 || tabs.Count == 1)));
        }
        if (extrasBelow.TryGetValue(tab.Key, out var below))
        {
            foreach (var section in below) stack.Children.Add(section);
        }
        return (new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, lists);
    }

    // ---------- one list ----------

    private FrameworkElement ListView(EntityList list, bool showLead)
    {
        var def = list.Def;
        var panel = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnSpacing = 6 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = def.Label, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Grid.SetColumn(tools, 1);
        head.Children.Add(tools);
        if (def.New is not null)
        {
            var add = new Button { Content = "+ เพิ่ม", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            AutomationProperties.SetAutomationId(add, $"add-{def.Key}");
            add.Click += (_, _) => Safe(list, Edit(list, null));
            tools.Children.Add(add);
        }
        // The skill hub takes files in and out: SKILL.md, the hub's .json and a zipped skill folder.
        if (def.Key == "skills")
        {
            var import = new Button { Content = "นำเข้า", Style = (Style)Application.Current.Resources["MimiGhostButton"] };
            AutomationProperties.SetAutomationId(import, $"import-{def.Key}");
            ToolTipService.SetToolTip(import, "ไฟล์ .md / .json หลายไฟล์พร้อมกัน หรือ .zip ทั้งโฟลเดอร์ skill (ของ Claude ก็ได้)");
            import.Click += (_, _) => Safe(list, ImportSkills(list));
            tools.Children.Add(import);
            var exportAll = new Button { Content = "ส่งออกทั้งหมด", Style = (Style)Application.Current.Resources["MimiGhostButton"] };
            AutomationProperties.SetAutomationId(exportAll, $"export-{def.Key}");
            ToolTipService.SetToolTip(exportAll, "skill ที่เขียนเองทุกตัวเป็นไฟล์ .json");
            exportAll.Click += (_, _) => Safe(list, ExportAllSkills(list));
            tools.Children.Add(exportAll);
        }
        var pageActions = def.Actions?.Where(action => !action.ForItem).ToList() ?? [];
        var refresh = new Button { Content = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(8, 5, 8, 5) };
        ToolTipService.SetToolTip(refresh, "โหลดใหม่");
        AutomationProperties.SetName(refresh, $"โหลด {def.Label} ใหม่");
        refresh.Click += (_, _) => list.Refresh();
        tools.Children.Add(refresh);
        panel.Children.Add(head);
        if (showLead && def.Lead.Length > 0) panel.Children.Add(new TextBlock { Text = def.Lead, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
        // What can be done with the page as a whole: each its own named button (the web's), never a menu that only says "do…".
        if (pageActions.Count > 0)
        {
            var bar = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            foreach (var action in pageActions)
            {
                var button = new Button { Content = action.Label, Style = (Style)Application.Current.Resources["MimiGhostButton"] };
                AutomationProperties.SetAutomationId(button, $"action-{def.Key}-{pageActions.IndexOf(action)}");
                button.Click += (_, _) => Safe(list, Run(list, action, default));
                bar.Children.Add(button);
            }
            panel.Children.Add(bar);
        }

        var error = new TextBlock { FontSize = 12, Foreground = Brush("MimiBadBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var note = new TextBlock { FontSize = 12, Foreground = Brush("MimiOkBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        panel.Children.Add(error);
        panel.Children.Add(note);
        var rows = new ItemsControl();
        AutomationProperties.SetAutomationId(rows, $"list-{def.Key}");
        panel.Children.Add(rows);
        var empty = new TextBlock { Text = "ยังไม่มีรายการ", FontSize = 12, Foreground = Brush("MimiFaintBrush"), Visibility = Visibility.Collapsed };
        panel.Children.Add(empty);

        // One object (profile, budget, defaults): its form sits in the page, as the web's, instead of behind a row.
        var inlineForm = def.Single && def.Save is not null && def.Fields is { Count: > 0 };
        var inlineHost = new StackPanel { Spacing = 10 };
        panel.Children.Add(inlineHost);
        JsonForm? openForm = null;
        var dirty = false;

        void PaintInline()
        {
            // A form the person is typing in is never rebuilt under their hands; it is replaced once saved.
            if (dirty && openForm is not null) return;
            inlineHost.Children.Clear();
            openForm = null;
            if (list.Rows.FirstOrDefault() is not { } row) return;
            // No lookups.Refresh() here: it asks the server for the settings, whose answer draws this form again — an endless loop.
            // The page asked for the lookups once when it was opened (Select).
            var edited = row.Item.Obj();
            var form = new JsonForm(edited, def.Fields, lookups);
            openForm = form;
            var save = new Button { Content = "บันทึก", Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = false };
            AutomationProperties.SetAutomationId(save, $"save-{def.Key}");
            // Marked only after the form has drawn itself: building it sets values that are not the person's edits.
            form.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                form.Edited += () =>
                {
                    dirty = true;
                    save.IsEnabled = true;
                };
            });
            save.Click += (_, _) =>
            {
                if (form.Problems.Count > 0)
                {
                    list.Error = $"แก้ JSON ก่อน: {string.Join(", ", form.Problems)}";
                    return;
                }
                dirty = false;
                save.IsEnabled = false;
                list.Save(edited, row.Id);
                list.Note = "กำลังบันทึก…";
            };
            inlineHost.Children.Add(form);
            var bar = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            bar.Children.Add(save);
            foreach (var action in def.Actions?.Where(action => action.ForItem && (action.When?.Invoke(row.Item) ?? true)) ?? [])
            {
                var button = new Button { Content = action.Label, Style = (Style)Application.Current.Resources["MimiGhostButton"] };
                button.Click += (_, _) => Safe(list, Run(list, action, row.Item));
                bar.Children.Add(button);
            }
            inlineHost.Children.Add(bar);
        }

        void Paint()
        {
            if (inlineForm)
            {
                PaintInline();
                empty.Visibility = list.Empty ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            rows.Items.Clear();
            // A list that is only its buttons (the gateway account's 2FA and password) has nothing to open.
            if (def.Fields is { Count: 0 } && def.Save is null && def.Delete is null)
            {
                empty.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (var row in list.Rows) rows.Items.Add(RowButton(list, row));
            empty.Visibility = list.Empty ? Visibility.Visible : Visibility.Collapsed;
        }
        list.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EntityList.Error))
            {
                error.Text = list.Error;
                error.Visibility = list.Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (e.PropertyName == nameof(EntityList.Note))
            {
                note.Text = list.Note;
                note.Visibility = list.Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (e.PropertyName == nameof(EntityList.Version))
            {
                Paint();
            }
        };
        return new Border { Background = Brush("MimiPanelBrush"), BorderBrush = Brush("MimiLineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 12), Child = panel };
    }

    private Button RowButton(EntityList list, EntityRow row)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = row.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (row.Subtitle.Length > 0) text.Children.Add(new TextBlock { Text = row.Subtitle, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        FrameworkElement content = text;
        if (list.Def.Key == "agents" && row.Item.ValueKind == JsonValueKind.Object && row.Item.S("avatar") is { Length: > 0 } stamp)
        {
            var rowContent = new Grid { ColumnSpacing = 10 };
            rowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowContent.Children.Add(new Avatar
            {
                Path = Mimi.Core.Net.MimiApi.AgentImagePath(row.Item.S("name"), "avatar", stamp),
                Initial = Mimi.Core.Protocol.MessageFormat.Initial(row.Title),
                Size = 34,
            });
            Grid.SetColumn(text, 1);
            rowContent.Children.Add(text);
            content = rowContent;
        }
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 4),
            Background = Brush("MimiRaisedBrush"),
        };
        AutomationProperties.SetName(button, row.Title);
        AutomationProperties.SetAutomationId(button, $"{list.Def.Key}-row-{row.Id}");
        button.Click += (_, _) => Safe(list, Edit(list, row));
        return button;
    }

    // ---------- dialogs ----------

    /// <summary>One ContentDialog at a time: a dialog opened right after another waits until that one has closed.</summary>
    private async Task<ContentDialogResult> ShowDialog(ContentDialog dialog)
    {
        for (var tries = 0; dialogOpen && tries < 50; tries++) await Task.Delay(50);
        dialogOpen = true;
        try
        {
            dialog.XamlRoot = XamlRoot;
            dialog.RequestedTheme = Services.Theme.Element;
            // WinUI caps a dialog at 548 px; the gallery and the 3D character need more.
            dialog.Resources["ContentDialogMaxWidth"] = 960d;
            for (var tries = 0; ; tries++)
            {
                try
                {
                    Log($"show dialog {dialog.Title} (try {tries})");
                    var shown = await dialog.ShowAsync();
                    Log($"dialog {dialog.Title} -> {shown}");
                    return shown;
                }
                catch (Exception error) when (tries < 20)
                {
                    Log($"dialog {dialog.Title} failed: {error.Message}");
                    // the last dialog is still closing
                    await Task.Delay(100);
                }
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    /// <summary>MIMI_DEBUG_LOG=<file>: the steps of the dialogs, for tests that cannot see the screen.</summary>
    private static void Log(string text)
    {
        if (Environment.GetEnvironmentVariable("MIMI_DEBUG_LOG") is { Length: > 0 } file) File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
    }

    /// <summary>Runs a dialog flow; what goes wrong shows on the list instead of vanishing.</summary>
    private static async void Safe(EntityList list, Task work)
    {
        try
        {
            await work;
        }
        catch (Exception problem)
        {
            Log($"flow failed: {problem}");
            list.Error = problem.Message;
        }
    }

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560, Padding = new Thickness(0, 0, 12, 0) };

    private async Task<bool> Confirm(string text)
    {
        var dialog = new ContentDialog { Title = "ยืนยัน", Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = "ตกลง", CloseButtonText = "ยกเลิก", DefaultButton = ContentDialogButton.Close };
        return await ShowDialog(dialog) == ContentDialogResult.Primary;
    }

    private async Task Tell(string title, string text)
    {
        // A selectable TextBlock: copyable, and screen readers (and UI tests) read it, which a read-only TextBox does not offer.
        var box = new TextBlock
        {
            Text = text,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
        };
        await ShowDialog(new ContentDialog { Title = title, Content = Scroll(box), CloseButtonText = "ปิด" });
    }

    /// <summary>What an action answered, readable (Controls/ResultView.cs), the JSON folded under it.</summary>
    private async Task Show(string title, string type, JsonElement reply)
    {
        var view = ResultView.Build(type, reply);
        await ShowDialog(new ContentDialog { Title = title, Content = Scroll(view), CloseButtonText = "ปิด" });
    }

    /// <summary>An item in a form: save, delete, and its actions (the form closes first; one dialog at a time).</summary>
    private async Task Edit(EntityList list, EntityRow? row, JsonObject? draft = null)
    {
        var def = list.Def;
        if (Opener?.Invoke(def, row) == true) return;
        lookups.Refresh();
        var item = row is null ? draft ?? def.New!() : row.Item.Obj();
        if (row is not null && row.Item.ValueKind == JsonValueKind.String) item = J.O(("name", JsonValue.Create(row.Item.GetString())));
        var form = new JsonForm(item, def.Fields, lookups);
        var content = new StackPanel { Spacing = 12 };
        // ชื่อที่แสดงกับชื่อภายใน (slug) ขึ้นก่อนฟอร์มอื่น (งาน 4) — ไม่อยู่ใน AgentFields จะได้ไม่มีสองช่องแก้ค่าเดียวกัน
        if (def.Key == "agents") content.Children.Add(AgentNames(list, item, row?.Id));
        content.Children.Add(form);
        // The web's agent page keeps its pictures, emoji sprites and per-tool policy in the form itself.
        StackPanel? extraParts = null;
        if (def.Key == "agents" && row is not null)
        {
            extraParts = (StackPanel)AgentExtras(list, item);
            content.Children.Add(extraParts);
        }
        if (def.Key == "presets") content.Children.Add(PresetExtras(item));
        // The files bundled with a skill (the Anthropic folder format) are the skill's own; the form only reads them.
        if (def.Key == "skills" && row is not null && row.Item.A("files").Any())
        {
            var files = new StackPanel { Spacing = 2 };
            files.Children.Add(new TextBlock { Text = $"ไฟล์ประกอบในโฟลเดอร์ของ skill ({row.Item.A("files").Count()} ไฟล์ — agent อ่านได้ตอนทำตาม skill และติดตัวตอนส่งออก .zip)", FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap });
            foreach (var file in row.Item.A("files")) files.Children.Add(new TextBlock { Text = $"· {file.GetString()}", FontSize = 12, IsTextSelectionEnabled = true, Foreground = Brush("MimiInkBrush") });
            content.Children.Add(files);
        }
        EntityAction? chosen = null;
        var exportMarkdown = false;
        var dialog = new ContentDialog
        {
            Title = row is null ? $"เพิ่ม: {def.Label}" : row.Title,
            CloseButtonText = "ปิด",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (def.Save is not null) dialog.PrimaryButtonText = "บันทึก";
        // Delete sits at the end of the form, away from the buttons at its foot where it was next to "save".
        var deleting = false;
        Button? delete = null;
        if (def.Delete is not null && row is not null && !def.Single && (def.CanDelete?.Invoke(row.Item) ?? true))
        {
            delete = new Button { Content = "ลบรายการนี้…", Foreground = Brush("MimiBadBrush"), Margin = new Thickness(0, 12, 0, 0) };
            AutomationProperties.SetAutomationId(delete, "dialog-delete");
            delete.Click += (_, _) =>
            {
                deleting = true;
                dialog.Hide();
            };
        }
        var actions = row is null ? [] : def.Actions?.Where(action => action.ForItem && (action.When?.Invoke(row.Item) ?? true)).ToList() ?? [];
        EntityAction? markdownAction = null;
        if (def.Key == "skills" && row is not null)
        {
            // The .md export is the skill's own two parts — frontmatter and instructions — built on this computer.
            markdownAction = new("ส่งออก .md", (_, _) => null);
            actions = [.. actions, markdownAction];
        }
        if (actions.Count > 0)
        {
            var bar = new StackPanel { Spacing = 6 };
            bar.Children.Add(new TextBlock { Text = "ทำกับรายการนี้", FontSize = 12, Foreground = Brush("MimiMutedBrush") });
            foreach (var action in actions)
            {
                var button = new Button { Content = action.Label, Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) =>
                {
                    if (ReferenceEquals(action, markdownAction)) exportMarkdown = true;
                    else chosen = action;
                    dialog.Hide();
                };
                bar.Children.Add(button);
            }
            content.Children.Add(bar);
        }
        if (delete is not null) content.Children.Add(delete);
        // What stops a save is said inside the dialog: the list's own error line is behind it.
        var problemLine = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 4, Foreground = Brush("MimiBadBrush"), Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(problemLine, "dialog-problem");
        var framed = new Grid();
        framed.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        framed.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        framed.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        framed.Children.Add(problemLine);
        var scrolled = Scroll(content);
        Grid.SetRow(scrolled, 2);
        framed.Children.Add(scrolled);
        if (extraParts is not null && delete is not null)
        {
            var jumps = new WrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            var top = (FrameworkElement)content.Children[0];
            (string Label, FrameworkElement Part)[] places =
            [
                ("ข้อมูลหลัก", top), ("รูป", (FrameworkElement)extraParts.Children[0]), ("อีโมจิ", (FrameworkElement)extraParts.Children[1]),
                ("เครื่องมือ", (FrameworkElement)extraParts.Children[2]), ("Workflow", (FrameworkElement)extraParts.Children[3]), ("ลบ", delete),
            ];
            foreach (var (label, part) in places)
            {
                var jump = new Button { Content = label == "ลบ" ? "ท้ายฟอร์ม" : label, FontSize = 12, Style = (Style)Application.Current.Resources["MimiGhostButton"], Padding = new Thickness(8, 3, 8, 3) };
                AutomationProperties.SetAutomationId(jump, $"jump-{places.ToList().FindIndex(place => place.Label == label)}");
                jump.Click += (_, _) => part.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                jumps.Children.Add(jump);
            }
            Grid.SetRow(jumps, 1);
            framed.Children.Add(jumps);
        }
        dialog.Content = framed;
        void Complain(string text)
        {
            problemLine.Text = text;
            problemLine.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        // False = it cannot be saved as it is; true also fills in what saving needs.
        bool Prepare()
        {
            if (form.Problems.Count > 0)
            {
                Complain($"แก้ JSON ก่อน: {string.Join(", ", form.Problems)}");
                return false;
            }
            Complain("");
            // ชื่อที่แสดงเป็นภาษาไทยล้วนไม่เหลือ a-z เลย: สร้างชื่อภายในให้ตอนบันทึก (งาน 4)
            if (def.Key == "agents" && item.Str("name").Length == 0)
            {
                var self = row?.Id;
                var taken = list.Rows.Select(entry => entry.Id).Where(id => id != self).Append("overseer").ToHashSet();
                item["name"] = AgentSlug.Unique(AgentSlug.Slug(item.Str("displayName"), "agent"), taken);
            }
            return true;
        }
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !Prepare();
        // An agent's pictures are stored the moment they are chosen: they are never "unsaved".
        string[] storedAtOnce = def.Key == "agents" ? ["avatar", "portrait", "sprites"] : [];
        // What the form started from, taken once it has drawn itself (a box writes its first value back after that).
        var opened = FormChanges.Snapshot(item, storedAtOnce);
        var drawn = false;
        dialog.Opened += (_, _) =>
        {
            if (drawn) return; // shown again: the edits made so far stay edits
            drawn = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => opened = FormChanges.Snapshot(item, storedAtOnce));
        };
        bool Unsaved() => def.Save is not null && (form.Problems.Count > 0 || FormChanges.Changed(opened, item, storedAtOnce));
        // Sends the save and waits to hear: null = taken (or no answer yet), else why it was refused.
        async Task<string?> Store()
        {
            var heard = new TaskCompletionSource<string?>();
            void Listen(string type, JsonElement json)
            {
                if (type == def.Reply) heard.TrySetResult(null);
                else if (type == "error" && def.Requests?.Contains(json.S("requestType")) == true) heard.TrySetResult(json.S("message", "ผิดพลาด"));
            }
            session.Raw += Listen;
            try
            {
                list.Save(item, row?.Id);
                list.Note = "กำลังบันทึก…";
                if (!session.Socket.IsOnline) return null; // it goes once the connection is back
                return await Task.WhenAny(heard.Task, Task.Delay(TimeSpan.FromSeconds(15))) == heard.Task ? await heard.Task : null;
            }
            finally
            {
                session.Raw -= Listen;
            }
        }
        // True = the form is done with. A refused save comes back with everything typed still in it.
        async Task<bool> Saved()
        {
            if (await Store() is not { } refused) return true;
            list.Note = "";
            if (Visibility != Visibility.Visible) return true; // gone to another page: the list says why
            Complain($"บันทึกไม่ได้: {refused}");
            return false;
        }
        // Until something ends the form for good: saved, deleted, or left with nothing to lose (or the person's say-so).
        while (true)
        {
            chosen = null;
            exportMarkdown = false;
            deleting = false;
            var result = await ShowDialog(dialog);
            if (result == ContentDialogResult.Primary && def.Save is not null)
            {
                if (await Saved()) return;
                continue;
            }
            if (deleting && row is not null)
            {
                if (await Confirm($"ลบ \"{row.Title}\"?"))
                {
                    list.Delete(row);
                    return;
                }
                if (Unsaved()) continue; // not deleting after all: back to the edits
                return;
            }
            if (!Unsaved()) break;
            // Closing, Esc, or one of the item's actions — which closes the form and works on what is stored.
            var acting = chosen is not null || exportMarkdown;
            var answer = await ShowDialog(new ContentDialog
            {
                Title = "ยังไม่ได้บันทึก",
                Content = new TextBlock { Text = acting ? "มีการแก้ที่ยังไม่บันทึก — คำสั่งนี้ใช้ข้อมูลที่บันทึกไว้ เลือก \"ทิ้งการแก้\" เพื่อทำคำสั่งต่อ" : "มีการแก้ที่ยังไม่บันทึก", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "บันทึก",
                SecondaryButtonText = "ทิ้งการแก้",
                CloseButtonText = "กลับไปแก้",
                DefaultButton = ContentDialogButton.Close,
            });
            if (answer == ContentDialogResult.Secondary) break;
            if (answer != ContentDialogResult.Primary || !Prepare() || !await Saved()) continue;
            // The action is not run behind a save still on its way (a rename changes what it would be run on).
            if (acting) list.Note = "กำลังบันทึก… บันทึกเสร็จแล้วสั่งอีกครั้ง";
            return;
        }
        if (exportMarkdown && row is not null)
        {
            await Task.Delay(150); // the form closes first
            await ExportSkillMarkdown(list, row);
            return;
        }
        if (chosen is not null && row is not null)
        {
            await Task.Delay(150); // the form closes first
            await Run(list, chosen, row.Item);
        }
    }

    /// <summary>Runs an action: questions, confirmation, then a frame (and its answer), an upload, a download or a delete.</summary>
    private async Task Run(EntityList list, EntityAction action, JsonElement item)
    {
        Log($"run {action.Label}");
        var input = new JsonObject();
        if (action.Ask is { Count: > 0 })
        {
            var form = new JsonForm(input, action.Ask, lookups);
            var ask = new ContentDialog { Title = action.Label, Content = Scroll(form), PrimaryButtonText = "ตกลง", CloseButtonText = "ยกเลิก", DefaultButton = ContentDialogButton.Primary };
            if (await ShowDialog(ask) != ContentDialogResult.Primary) return;
        }
        if (action.Confirm is { } question && !await Confirm(question)) return;
        list.Error = "";
        if (action.View == "chat")
        {
            App.Instance?.ChatWithAgent(item.S("name"));
            return;
        }
        if (action.View == "gallery")
        {
            await Gallery(list, item);
            return;
        }
        if (action.View == "vrm")
        {
            await Character(list, item);
            return;
        }
        if (action.View == "graph")
        {
            var graph = WorkflowGraph.Create(item, Math.Max(320, ActualWidth - 60), Math.Max(360, ActualHeight - 220));
            await ShowDialog(new ContentDialog { Title = action.Label, Content = graph, CloseButtonText = "ปิด" });
            return;
        }
        try
        {
            if (action.UploadPath is { } upload)
            {
                var picker = new FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
                if (action.UploadFilter == "image")
                {
                    foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }) picker.FileTypeFilter.Add(extension);
                }
                else picker.FileTypeFilter.Add(action.UploadFilter ?? "*");
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                await using var stream = await file.OpenStreamForReadAsync();
                list.Note = "กำลังอัปโหลด…";
                var path = upload(item, input);
                if (path.EndsWith("name=", StringComparison.Ordinal)) path += Uri.EscapeDataString(file.Name);
                var uploaded = await session.Api.SendBody(HttpMethod.Post, path, stream, string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType);
                list.Note = $"อัปโหลด {file.Name} แล้ว";
                // An uploaded file may go on into a frame (a knowledge document takes the attachment id).
                if (uploaded.ValueKind == JsonValueKind.Object && uploaded.TryGetProperty("id", out var uploadedId) && uploadedId.ValueKind == JsonValueKind.String)
                {
                    input["attachmentId"] = uploadedId.GetString();
                    if (action.Frame(item, input) is { } next)
                    {
                        if (action.Reply is null) session.Send(next);
                        else
                        {
                            var nextType = JsonDocument.Parse(next).RootElement.GetProperty("type").GetString();
                            var reply = await session.Ask(next, action.Reply, nextType, timeout: TimeSpan.FromMinutes(3));
                            await Show(action.Label, action.Reply, reply);
                        }
                    }
                }
                list.Refresh();
                return;
            }
            if (action.DeletePath is { } remove)
            {
                await session.Api.SendBody(HttpMethod.Delete, remove(item));
                list.Note = "ลบแล้ว";
                list.Refresh();
                return;
            }
            if (action.DownloadPath is { } download)
            {
                var (path, name) = download(item);
                var picker = new FileSavePicker { SuggestedFileName = name };
                var extension = Path.GetExtension(name);
                picker.FileTypeChoices.Add(extension.Length > 0 ? extension : "ไฟล์", [extension.Length > 0 ? extension : ".bin"]);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
                var target = await picker.PickSaveFileAsync();
                if (target is null) return;
                list.Note = "กำลังดาวน์โหลด…";
                var bytes = await session.Api.Bytes(path);
                await File.WriteAllBytesAsync(target.Path, bytes);
                list.Note = $"บันทึกที่ {target.Path} แล้ว";
                return;
            }
            if (action.PostPath is { } post || action.GetPath is not null)
            {
                list.Note = "กำลังทำ…";
                var reply = action.PostPath is { } target2
                    ? await session.Api.PostJson(target2, input)
                    : await session.Api.SendBody(HttpMethod.Get, action.GetPath!);
                list.Note = "เสร็จแล้ว";
                if (reply.ValueKind == JsonValueKind.Undefined) await Tell(action.Label, "เรียบร้อย");
                else await Show(action.Label, "", reply);
                return;
            }
            var frame = action.Frame(item, input);
            if (frame is null) return;
            var type = JsonDocument.Parse(frame).RootElement.GetProperty("type").GetString();
            if (action.Reply is null)
            {
                session.Send(frame);
                list.Note = "ส่งแล้ว";
                return;
            }
            list.Note = "กำลังทำ…";
            Log($"ask {frame}");
            var answer = await session.Ask(frame, action.Reply, type, timeout: TimeSpan.FromMinutes(3));
            Log($"answer {answer.GetRawText()[..Math.Min(300, answer.GetRawText().Length)]}");
            list.Note = "";
            if (answer.TryGetProperty("url", out var url) && url.GetString() is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            {
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                list.Note = "เปิดหน้าเข้าสู่ระบบในเบราว์เซอร์แล้ว — ทำต่อในเบราว์เซอร์ แล้วกดโหลดใหม่";
                return;
            }
            await Show(action.Label, action.Reply, answer);
            list.Refresh();
        }
        catch (Exception problem)
        {
            Log($"action failed: {problem}");
            list.Note = "";
            list.Error = $"{action.Label}: {problem.Message}";
        }
    }

    // ---------- skills in and out ----------

    /// <summary>
    /// Skills from files the person picks: <c>.md</c> (Mimi's or Claude's — <c>allowed-tools</c>) and the hub's
    /// <c>.json</c> become drafts; a <c>.zip</c> is a whole skill folder and goes up as is. One draft opens in
    /// the editor first; several are saved at once, keeping only tools this server has (the web's rules).
    /// </summary>
    private async Task ImportSkills(EntityList list)
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        foreach (var extension in new[] { ".md", ".markdown", ".json", ".zip" }) picker.FileTypeFilter.Add(extension);
        var picked = await picker.PickMultipleFilesAsync();
        if (picked.Count == 0) return;
        list.Error = "";
        list.Note = picked.Any(file => file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ? "กำลังนำเข้า…" : "";
        var drafts = new List<JsonObject>();
        var fromZip = new List<string>();
        foreach (var file in picked)
        {
            if (file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await using var stream = await file.OpenStreamForReadAsync();
                var reply = await session.Api.SendBody(HttpMethod.Post, "/api/skill-archive", stream, "application/zip");
                if (reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("name", out var saved) && saved.ValueKind == JsonValueKind.String)
                    fromZip.Add(saved.GetString()!);
                continue;
            }
            var text = await File.ReadAllTextAsync(file.Path);
            if (file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) drafts.AddRange(Skills.ParseJson(text));
            else if (Skills.ParseMarkdown(text, file.Name) is { } draft) drafts.Add(draft);
        }
        if (drafts.Count == 0 && fromZip.Count == 0)
        {
            list.Note = "";
            list.Error = "ไม่พบ skill ในไฟล์ — ต้องมีชื่อและคำสั่ง (หรือเป็น .zip ที่มี SKILL.md)";
            return;
        }
        if (drafts.Count == 1 && fromZip.Count == 0)
        {
            list.Note = "";
            await Edit(list, null, drafts[0]);
            return;
        }
        var known = lookups.Items("tools").Select(tool => tool.S("name")).ToHashSet();
        var clash = drafts.Where(draft => list.Rows.Any(row => row.Id == draft.Str("name"))).Select(draft => draft.Str("name")).ToList();
        if (clash.Count > 0 && !await Confirm($"มี skill ชื่อซ้ำ จะเขียนทับ: {string.Join(", ", clash)}"))
        {
            list.Note = "";
            return;
        }
        foreach (var draft in drafts)
        {
            // A skill without its own model never uses tools; an unknown one on a server is dropped, not refused.
            var kept = new JsonArray();
            if (draft.Str("model").Length > 0 && draft["tools"] is JsonArray listed)
            {
                foreach (var tool in listed.Where(tool => tool is JsonValue text && text.TryGetValue<string>(out var name) && known.Contains(name)))
                    kept.Add(tool!.DeepClone());
            }
            draft["tools"] = kept;
            list.Save(draft, null);
        }
        var parts = new List<string>();
        if (drafts.Count > 0) parts.Add($"นำเข้า {drafts.Count} skill");
        if (fromZip.Count > 0) parts.Add($"จาก zip: {string.Join(", ", fromZip)}");
        list.Note = string.Join(" · ", parts);
    }

    /// <summary>One skill as a SKILL.md the person can share or hand to Claude.</summary>
    private async Task ExportSkillMarkdown(EntityList list, EntityRow row)
    {
        var picker = new FileSavePicker { SuggestedFileName = $"{row.Id}.md" };
        picker.FileTypeChoices.Add("Skill (.md)", [".md"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;
        await File.WriteAllTextAsync(target.Path, Skills.BuildMarkdown(row.Item));
        list.Note = $"บันทึกที่ {target.Path} แล้ว";
    }

    /// <summary>Every skill the person wrote as one .json (the web client's export-all).</summary>
    private async Task ExportAllSkills(EntityList list)
    {
        var mine = list.Rows.Where(row => !row.Item.B("builtin")).ToList();
        if (mine.Count == 0)
        {
            list.Error = "ยังไม่มี skill ที่เขียนเอง — ส่งออกได้เฉพาะ skill ของคุณ";
            return;
        }
        var picker = new FileSavePicker { SuggestedFileName = $"mimi-skills-{DateTime.Now:yyyyMMdd-HHmm}.json" };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;
        await File.WriteAllTextAsync(target.Path, Skills.BuildExportJson(mine.Select(row => row.Item)));
        list.Note = $"บันทึก {mine.Count} skill ที่ {target.Path} แล้ว";
    }
}
