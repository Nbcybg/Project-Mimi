using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Views;
using Mimi.App.Controls;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Net;
using Windows.Graphics;

namespace Mimi.App;

public enum Page
{
    Connect,
    Chats,
    Chat,
    Settings,
    Search,
    Inbox,
    Agents,
    Hub,
    Workflows,
    Overseer,
    MimiSettings,
    WorkflowEditor,
    Setup,
    Help,
}

/// <summary>
/// The window: a narrow floating window at the bottom right like the Electron app (410 × 820), its place
/// remembered; closing it only hides it to the tray. Pages switch inside it.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly SizeInt32 DefaultSize = new(410, 820);
    private const int Margin = 12;

    private readonly App app;
    private readonly Dictionary<Page, FrameworkElement> pages = [];
    private bool quitting;
    private bool chatSolo;

    internal MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        LayoutDirection.Follow(this, Root);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Caption);
        void PlaceMenu() => MoreMenu.Placement = LayoutDirection.TrailingEdge;
        PlaceMenu();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(PlaceMenu); // the main window lives as long as the app
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Mimi.ico"));
        AppWindow.Title = "Mimi";
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 340;
            presenter.PreferredMinimumHeight = 560;
            presenter.IsAlwaysOnTop = app.Config.Window.OnTop;
        }
        Services.Theme.Apply(app.Config.Theme, Root, AppWindow, app.ChosenPalette);
        Place();
        AppWindow.Closing += (_, args) =>
        {
            if (quitting) return;
            args.Cancel = true;
            Hide();
        };
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange) Remember();
            if (args.DidVisibilityChange) app.WindowVisibilityChanged(AppWindow.IsVisible);
        };
        Activated += (_, args) =>
        {
            var active = args.WindowActivationState != WindowActivationState.Deactivated;
            app.WindowActiveChanged(active);
            if (!active && app.Config.Window.HideOnBlur && AppWindow.IsVisible) Hide();
        };
    }

    public Page CurrentPage { get; private set; } = Page.Connect;
    public nint Handle => Win32Interop.GetWindowFromWindowId(AppWindow.Id);
    public bool Showing => AppWindow.IsVisible;
    /// <summary>The window is minimised (a tray click should restore it, not hide it).</summary>
    public bool Minimized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void Place()
    {
        var saved = app.Config.Window.Bounds;
        if (saved is not null)
        {
            var area = DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.None);
            if (area is not null)
            {
                AppWindow.MoveAndResize(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
                if (app.Config.Window.Maximized && AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.Maximize();
                return;
            }
        }
        var work = DisplayArea.Primary.WorkArea;
        var height = Math.Min(DefaultSize.Height, work.Height - 2 * Margin);
        AppWindow.MoveAndResize(new RectInt32(work.X + work.Width - DefaultSize.Width - Margin, work.Y + work.Height - height - Margin, DefaultSize.Width, height));
    }

    private void Remember()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        app.Config.Window.Maximized = presenter.State == OverlappedPresenterState.Maximized;
        if (!app.Config.Window.Maximized)
        {
            app.Config.Window.Bounds = new WindowBounds(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        }
        app.SaveConfig(later: true);
    }

    public void SetOnTop(bool onTop)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
    }

    public void ShowAndFocus()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        BringOnScreen();
        AppWindow.Show();
        Activate();
        Native.Win32.SetForegroundWindow(Handle);
    }

    /// <summary>A monitor that was unplugged or a changed resolution can leave the saved place off every screen: put the window back.</summary>
    private void BringOnScreen()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
        var rect = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        var work = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Nearest).WorkArea;
        var visibleWidth = Math.Min(rect.X + rect.Width, work.X + work.Width) - Math.Max(rect.X, work.X);
        var visibleHeight = Math.Min(rect.Y + rect.Height, work.Y + work.Height) - Math.Max(rect.Y, work.Y);
        if (visibleWidth >= 120 && visibleHeight >= 80) return;
        var width = Math.Min(rect.Width, work.Width - 2 * Margin);
        var height = Math.Min(rect.Height, work.Height - 2 * Margin);
        AppWindow.MoveAndResize(new RectInt32(work.X + work.Width - width - Margin, work.Y + work.Height - height - Margin, width, height));
    }

    public void Hide() => AppWindow.Hide();

    public void Quit()
    {
        quitting = true;
        Close();
    }

    public void AddPage(Page page, FrameworkElement view)
    {
        view.Visibility = Visibility.Collapsed;
        pages[page] = view;
        Pages.Children.Add(view);
    }

    public void Show(Page page, string? title = null)
    {
        var turned = page != CurrentPage;
        CurrentPage = page;
        foreach (var (key, view) in pages) view.Visibility = key == page ? Visibility.Visible : Visibility.Collapsed;
        if (turned && pages.TryGetValue(page, out var shown)) Controls.Motion.Enter(shown);
        UpdateHeader();
        // The chat list is the home (the web's side panel); every other page goes back to it.
        BackButton.Visibility = page == Page.Chats ? Visibility.Collapsed : Visibility.Visible;
        ConnText.Visibility = page == Page.Chats ? Visibility.Visible : Visibility.Collapsed;
        Dot.Visibility = page == Page.Chats ? Visibility.Collapsed : Visibility.Visible;
        ChatsButton.Visibility = page is Page.Chats or Page.Chat ? Visibility.Collapsed : Visibility.Visible;
        // The home page has its own search box and a Settings button in its bar below: not twice on one screen.
        SearchButton.Visibility = SettingsButton.Visibility = page == Page.Chats ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Text = title ?? page switch
        {
            Page.Chats => "Mimi",
            Page.Settings => Loc.T("common.settings"),
            Page.Search => Loc.T("common.search"),
            Page.Inbox => Loc.T("common.notifications"),
            Page.Agents => Loc.T("common.assistants"),
            Page.Hub => Loc.T("common.shared_hub"),
            Page.Workflows => Loc.T("common.automation"),
            Page.Overseer => Loc.T("common.setup_assistant"),
            Page.MimiSettings => Loc.T("common.settings"),
            Page.WorkflowEditor => Loc.T("common.automation"),
            Page.Help => Loc.T("help.title"),
            _ => "Mimi",
        };
        RefreshAttention();
        app.PageChanged(page);
    }

    /// <summary>
    /// The character chat is the whole window (the web's .solo screen): its own glass buttons replace this
    /// window's header until the chat is left or the character is switched off.
    /// </summary>
    public void SetChatSolo(bool solo)
    {
        chatSolo = solo;
        UpdateHeader();
    }

    private void UpdateHeader() =>
        // The workflow editor has its own back button and name: the header would only take height from the canvas.
        Header.Visibility = CurrentPage is Page.Connect or Page.Setup or Page.WorkflowEditor || (CurrentPage == Page.Chat && chatSolo)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public void SetTitle(string title)
    {
        if (CurrentPage == Page.Chat) TitleText.Text = title.Length > 0 ? title : Loc.T("common.chat");
    }

    /// <summary>The connection dot and the line under the header.</summary>
    public void Connection(SocketState state)
    {
        var (brush, text) = state switch
        {
            SocketState.Online => ("MimiOkBrush", ""),
            SocketState.Connecting => ("MimiWarnBrush", Loc.T("common.connecting")),
            SocketState.Offline offline => ("MimiWarnBrush", offline.RetryIn > TimeSpan.Zero ? Loc.T("main.disconnected_retrying_in_s", ("seconds", Math.Ceiling(offline.RetryIn.TotalSeconds))) : Loc.T("main.disconnected_reconnecting")),
            SocketState.RateLimited => ("MimiBadBrush", Loc.T("main.too_many_wrong_passwords_it_retries")),
            SocketState.AppTooOld => ("MimiBadBrush", Loc.T("main.the_server_needs_a_newer_app")),
            _ => ("MimiFaintBrush", ""),
        };
        Dot.Fill = (Brush)Application.Current.Resources[brush];
        ConnText.Text = Loc.T(state is SocketState.Online ? "main.online" : "main.offline");
        ConnText.Foreground = (Brush)Application.Current.Resources[state is SocketState.Online ? "MimiOkBrush" : "MimiBadBrush"];
        OfflineText.Text = text;
        Offline.Visibility = text.Length > 0 && CurrentPage != Page.Connect ? Visibility.Visible : Visibility.Collapsed;
    }

    private Microsoft.UI.Xaml.DispatcherTimer? attentionClock;

    /// <summary>
    /// The bars under the header: every question still waiting for the user, whatever chat it came from (it names the agent and
    /// the chat, so it need not be hidden from the other chats), and the PC agent's questions at the computer's own screen
    /// with the time left (nobody answering in time counts as "no").
    /// </summary>
    public void RefreshAttention()
    {
        var items = app.Session.Attention.BarItems;
        Attention.Children.Clear();
        if (items.Count == 0 || CurrentPage == Page.Connect)
        {
            Attention.Visibility = Visibility.Collapsed;
            attentionClock?.Stop();
            return;
        }
        var clocks = new List<(TextBlock Text, DateTimeOffset Until)>();
        foreach (var item in items.Take(3))
            Attention.Children.Add(item.IsLogin ? LoginQuestion(item, clocks) : item.AnsweredHere ? BackgroundQuestion(item) : AttentionRow(item, clocks));
        if (items.Count > 3)
        {
            Attention.Children.Add(new TextBlock
            {
                Text = Loc.T("main.and_more_waiting", ("count", items.Count - 3)),
                FontSize = 12,
                Foreground = Services.Theme.Brush("Muted"),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        Attention.Visibility = Visibility.Visible;
        if (clocks.Count == 0)
        {
            attentionClock?.Stop();
            return;
        }
        void Tick()
        {
            foreach (var (text, until) in clocks) text.Text = Left(until);
        }
        Tick();
        if (attentionClock is null)
        {
            attentionClock = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        }
        // One timer, re-pointed at the clocks that are on screen now.
        attentionClock.Tick -= OnAttentionTick;
        attentionTick = Tick;
        attentionClock.Tick += OnAttentionTick;
        attentionClock.Start();
    }

    private Action? attentionTick;

    private void OnAttentionTick(object? sender, object e) => attentionTick?.Invoke();

    private static string Left(DateTimeOffset until)
    {
        var left = until - DateTimeOffset.Now;
        return left <= TimeSpan.Zero ? Loc.T("main.time_is_up") : Loc.T("main.left", ("minutes", (int)left.TotalMinutes), ("seconds", $"{left.Seconds:00}"));
    }

    /// <summary>
    /// A question of background work (a schedule, a workflow, the Overseer): no chat shows a card for it, so the bar
    /// says what is asked and takes the answer. Only "this once" — wider grants are given from a card in a chat.
    /// </summary>
    private FrameworkElement BackgroundQuestion(Mimi.Core.Chat.AttentionItem item)
    {
        var who = item.Agent.Length > 0 ? app.Session.AgentName(item.Agent) : "Mimi";
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock { Text = Loc.T("main.background_work_asks_permission", ("who", who), ("summary", item.Summary)), FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Services.Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = $"{item.Tool}{(item.Risk.Length > 0 ? $" ({item.Risk})" : "")} {item.Detail}", FontSize = 11.5, Foreground = Services.Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true });
        var allow = new Button { Content = Loc.T("common.allow_once"), FontSize = 12, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var deny = new Button { Content = Loc.T("common.deny"), FontSize = 12 };
        AutomationProperties.SetAutomationId(allow, $"attention-allow-{item.Id}");
        AutomationProperties.SetAutomationId(deny, $"attention-deny-{item.Id}");
        void Answer(bool yes)
        {
            allow.IsEnabled = deny.IsEnabled = false; // the row goes when the core says the question is settled
            app.Session.Send(Mimi.Core.Protocol.ClientFrames.PermissionResponse(item.Id, yes));
        }
        allow.Click += (_, _) => Answer(true);
        deny.Click += (_, _) => Answer(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(allow);
        buttons.Children.Add(deny);
        body.Children.Add(buttons);
        var card = new Border
        {
            Child = body,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(12),
            Background = Services.Theme.Brush("Raised"),
            BorderBrush = Services.Theme.Brush("Warn"),
            BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetAutomationId(card, $"attention-{item.Id}");
        return card;
    }

    /// <summary>
    /// A sign-in the agent asked for (WP5 5e): the browser window is open on the PC and the user types their password
    /// there — never here, so the card has no input field. It only takes "finished" and "cancel", and nothing is ever
    /// read from the page. While the wait lasts, the agent's browser tools on that profile are locked.
    /// </summary>
    private FrameworkElement LoginQuestion(Mimi.Core.Chat.AttentionItem item, List<(TextBlock Text, DateTimeOffset Until)> clocks)
    {
        var who = item.Agent.Length > 0 ? app.Session.AgentName(item.Agent) : "Mimi";
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("main.sign_in_request", ("who", who), ("url", item.Url), ("computer", item.PcName ?? "PC")),
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Services.Theme.Brush("Ink"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        });
        if (item.Detail.Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Loc.T("main.sign_in_reason", ("reason", item.Detail)),
                FontSize = 11.5,
                Foreground = Services.Theme.Brush("Muted"),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextSelectionEnabled = true,
            });
        }
        var done = new Button { Content = Loc.T("main.sign_in_done"), FontSize = 12, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = Loc.T("common.cancel"), FontSize = 12 };
        AutomationProperties.SetAutomationId(done, $"attention-login-done-{item.Id}");
        AutomationProperties.SetAutomationId(cancel, $"attention-login-cancel-{item.Id}");
        void Answer(string outcome)
        {
            // The row itself goes when the core broadcasts pc-login-done; the buttons stop working at once.
            done.IsEnabled = cancel.IsEnabled = false;
            app.Session.Send(Mimi.Core.Protocol.ClientFrames.PcLoginDone(item.Id, outcome));
        }
        done.Click += (_, _) => Answer("done");
        cancel.Click += (_, _) => Answer("cancel");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (item.ExpiresAt is { } until)
        {
            var clock = new TextBlock { FontSize = 12, Foreground = Services.Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center, Opacity = .85 };
            clocks.Add((clock, until));
            buttons.Children.Add(clock);
        }
        buttons.Children.Add(done);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        var card = new Border
        {
            Child = body,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(12),
            Background = Services.Theme.Brush("Raised"),
            BorderBrush = Services.Theme.Brush("Info"),
            BorderThickness = new Thickness(1),
        };
        ToolTipService.SetToolTip(card, Loc.T("main.sign_in_typed_in_the_window"));
        AutomationProperties.SetAutomationId(card, $"attention-login-{item.Id}");
        return card;
    }

    private FrameworkElement AttentionRow(Mimi.Core.Chat.AttentionItem item, List<(TextBlock Text, DateTimeOffset Until)> clocks)
    {
        var session = app.Session;
        var chat = item.ChatId is { } id ? session.Chats.FirstOrDefault(known => known.Id == id) : null;
        var who = item.Agent.Length > 0 ? session.AgentName(item.Agent) : "Mimi";
        // A direct chat is named after its agent already; a group (or any other chat) adds its title.
        var where = chat is not null && !(chat.Kind == "direct" && chat.AgentNames.Count == 1 && chat.AgentNames[0] == item.Agent) ? $"{who} · {session.ChatTitle(chat)}" : who;
        var open = app.OpenChatId;
        var inThisChat = item.ChatId is { } chatId && open == chatId;
        var text = item.AtPc
            ? Loc.T("main.waits_for_approval_on_the_screen", ("where", where), ("computer", item.PcName ?? "PC"), ("summary", item.Summary))
            : Loc.T("main.waits_for_approval", ("where", where), ("what", (inThisChat ? Loc.T("main.see_the_card_in_this_chat") : item.ChatId is null ? item.Summary : Loc.T("main.tap_to_open_the_chat"))));
        var ink = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x2A, 0x1D, 0x05));
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mark = new TextBlock { Text = item.AtPc ? "\uD83D\uDCBB" : "!", FontWeight = Microsoft.UI.Text.FontWeights.Bold, FontSize = 14, Foreground = ink, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        grid.Children.Add(mark);
        grid.Children.Add(label);
        if (item.ExpiresAt is { } until)
        {
            var clock = new TextBlock { FontSize = 12, Foreground = ink, Opacity = .85, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(clock, 2);
            grid.Children.Add(clock);
            clocks.Add((clock, until));
        }
        var row = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(12),
            Background = Services.Theme.Brush(item.AtPc ? "Info" : "Warn"),
            BorderThickness = new Thickness(0),
        };
        if (item.AtPc) ToolTipService.SetToolTip(row, Loc.T("main.you_must_approve_on_the_pcs"));
        AutomationProperties.SetAutomationId(row, item.AtPc ? $"attention-pc-{item.Id}" : $"attention-{item.Id}");
        row.Click += (_, _) =>
        {
            if (item.ChatId is { } target && open != target) app.OpenChat(target);
        };
        return row;
    }

    /// <summary>The unread count on the bell.</summary>
    public void InboxUnread(int unread, string badge)
    {
        InboxBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        InboxCount.Text = badge;
        AutomationProperties.SetName(InboxButton, unread > 0 ? Loc.T("common.notifications_new", ("unread", unread)) : Loc.T("common.notifications"));
    }

    private void OnAgents(object sender, RoutedEventArgs e) => app.ShowManage(Page.Agents);
    private void OnHub(object sender, RoutedEventArgs e) => app.ShowManage(Page.Hub);
    private void OnWorkflows(object sender, RoutedEventArgs e) => app.ShowManage(Page.Workflows);
    private void OnOverseer(object sender, RoutedEventArgs e) => app.ShowManage(Page.Overseer);
    private void OnMimiSettings(object sender, RoutedEventArgs e) => app.ShowManage(Page.MimiSettings);
    private void OnOverseerChat(object sender, RoutedEventArgs e) => _ = app.ChatWithOverseer();
    private void OnSearch(object sender, RoutedEventArgs e) => app.ShowSearch();
    private void OnInbox(object sender, RoutedEventArgs e) => app.ShowInbox();

    private void OnSearchKey(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (CurrentPage != Page.Connect) app.ShowSearch();
    }

    private void OnBack(object sender, RoutedEventArgs e) => app.Back();

    /// <summary>Where a dialog opened from a page of the window is shown.</summary>
    internal XamlRoot? DialogRoot => Root.XamlRoot;
    private void OnWorkspace(object sender, RoutedEventArgs e) => app.ShowWorkspace();
    private void OnSetup(object sender, RoutedEventArgs e) => app.ShowSetup();

    /// <summary>The window's content root: the theme is set on it.</summary>
    public FrameworkElement RootElement => Root;
    private void OnChats(object sender, RoutedEventArgs e) => app.ShowChats();
    private void OnSettings(object sender, RoutedEventArgs e) => app.ShowSettings();
    private void OnHelp(object sender, RoutedEventArgs e) => app.ShowHelp();
}
