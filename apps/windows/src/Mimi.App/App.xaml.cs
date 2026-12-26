using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.AppLifecycle;
using Mimi.App.Audio;
using Mimi.App.Native;
using Mimi.App.Services;
using Mimi.App.Views;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using ChatView = Mimi.App.Views.ChatView;
using Mimi.App.Controls;

namespace Mimi.App;

/// <summary>Runs work on the window's thread.</summary>
internal sealed class WinUiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    /// <summary>The timers of delayed posts that have not fired yet (the queue alone would not keep them alive).</summary>
    private readonly HashSet<Microsoft.UI.Dispatching.DispatcherQueueTimer> timers = [];

    public void Post(Action action)
    {
        if (queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
    }

    /// <summary>Always queued, also from the UI thread: a batch of streaming runs after the frames already waiting.</summary>
    public void PostNext(Action action) => queue.TryEnqueue(() => action());

    /// <summary>A one-shot timer on the same thread: streaming draws at most one update per interval.</summary>
    public void PostAfter(TimeSpan delay, Action action)
    {
        if (delay <= TimeSpan.Zero)
        {
            PostNext(action);
            return;
        }
        var timer = queue.CreateTimer();
        timer.Interval = delay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timers.Remove(timer);
            action();
        };
        timers.Add(timer);
        timer.Start();
    }
}

/// <summary>
/// The app: what the Electron app's remote.cjs did, natively. It holds no core and no database — only
/// the server address and choices (config.json) and, while signed in, the session token sealed with
/// DPAPI (session.dpapi). Signing out (in the app, from the tray, by auto-lock, or an expired session)
/// ends the session on the server, stops the PC agent, and wipes the token and the cache.
/// Closing the window hides it; the app lives in the tray.
/// </summary>
public sealed partial class App : Application
{
    public static App? Instance { get; private set; }

    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private static readonly string? UpdateRepo = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "UpdateRepo")?.Value is { Length: > 0 } repo ? repo : null;

    private readonly AppInstance instance;
    private readonly bool background;
    private readonly AppFolders folders = AppFolders.ForUser();
    private readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly HttpClient http = new(new NoProgressHandler(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private SessionVault vault = null!;
    private MainWindow window = null!;
    private WinUiDispatcher ui = null!;
    private TrayIcon? tray;
    private Toasts toasts = null!;
    private readonly WindowsPush push = new();
    /// <summary>This computer's WNS channel as the signed-in server knows it.</summary>
    private string? pushChannel;
    private PcAgentHost pc = null!;
    private TurnUndoClient turnUndo = null!;
    private static readonly TextKey ConsentTitle = Loc.Key("app.mimi_asks_permission_on_this_computer");
    private ConsentQueue consents = null!;
    private ConnectViewModel connect = null!;
    private ChatListViewModel chatList = null!;
    private ChatViewModel chat = null!;
    private ChatView chatView = null!;
    private ChatListView chatListView = null!;
    private SettingsView settingsView = null!;
    private SearchView searchView = null!;
    private InboxViewModel inbox = null!;
    private Lookups lookups = null!;
    /// <summary>The connector and connection lists the settings card shows (Hub/Lookups.cs).</summary>
    internal Lookups ConnectorLookups => lookups;
    private StageData stageData = null!;
    private WorkflowEditor workflowEditor = null!;
    private SetupWizard setup = null!;
    private HelpView helpView = null!;
    private Page? helpReturn;
    private long? helpReturnChat;
    private bool setupOffered;
    private Speaker? speaker;
    private ThemePalette? palette;

    /// <summary>The theme file in use, or null (the main window paints itself before there is a chat to ask).</summary>
    internal ThemePalette? ChosenPalette => palette;
    private readonly Dictionary<Page, ManagePage> managed = [];
    private SavedSession? current;
    private DispatcherQueueTimer? saveTimer;
    private DispatcherQueueTimer? lockTimer;
    private bool windowActive;
    private bool signingOut;
    private bool quitting;
    private bool updating;
    /// <summary>A catch-up fetch is running (a socket reconnect and a push may ask at the same time).</summary>
    private bool notificationsSyncing;
    /// <summary>The first catch-up after sign-in only remembers where things stand; it shows nothing.</summary>
    private bool notificationsBaselined;

    internal AppConfig Config { get; private set; } = null!;
    /// <summary>The window, for the file pickers of the pages.</summary>
    internal nint WindowHandle => window.Handle;
    internal MimiSession Session { get; private set; } = null!;
    /// <summary>The chat on screen, or null when another page is showing.</summary>
    internal long? OpenChatId => window.CurrentPage == Page.Chat && chat.ChatId != 0 ? chat.ChatId : null;
    internal Images Images { get; private set; } = null!;
    internal UpdateInfo? PendingUpdate { get; private set; }
    internal string PcStatus => Config.PcAgent.Enabled ? (current is null ? Loc.T("app.waiting_for_sign_in") : pc.Status) : Loc.T("common.off");

    public App(AppInstance instance, string[] args)
    {
        Instance = this;
        this.instance = instance;
        // Started by a push while it was not running: into the tray, like a start with Windows.
        background = args.Contains("--background") || IsPushStart();
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Trace.WriteLine(e.Exception);
            // MIMI_DEBUG_LOG=<file>: the same note for a test that cannot see the screen.
            if (Environment.GetEnvironmentVariable("MIMI_DEBUG_LOG") is { Length: > 0 } file)
            {
                try
                {
                    File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} unhandled: {e.Exception}\n");
                }
                catch (IOException)
                {
                }
            }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Launch();
        }
        catch (Exception error)
        {
            // A start that fails leaves a note for whoever looks (the window may never appear).
            try
            {
                Directory.CreateDirectory(folders.Cache);
                File.WriteAllText(Path.Combine(folders.Cache, "start-error.txt"), error.ToString());
            }
            catch (IOException)
            {
            }
            throw;
        }
    }

    private void Launch()
    {
        // Events cannot be set in Application XAML; the shared text menu is hooked here instead. Not in the
        // constructor: reading the Application's resources there fails (E_UNEXPECTED) before the app has launched.
        (Resources["MimiTextMenu"] as MenuFlyout)?.Opening += OnTextMenuOpening;
        // Every "?" beside a label opens the guide (at its topic, or the current page's) — see Controls/HelpTip.cs.
        HelpTip.OpenGuide = topic => ShowHelp(topic);
        ui = new WinUiDispatcher(DispatcherQueue.GetForCurrentThread());
        // WebView2 (Workspace browser, 3D character, terminal) keeps its profile with the app's other local data,
        // which signing out wipes — not beside Mimi.exe.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(folders.Cache, "WebView2"));
        Config = AppConfig.Read(folders.Config, home);
        // WP4 graphics: this computer's choices, picked once from the GPU on a fresh install
        // (a 4 GB card starts at Medium), then kept. Applied to Current before any page reads it.
        GraphicsSettings.Current = Config.Graphics;
        if (!Config.Graphics.Initialized)
        {
            var adapter = Services.GpuProbe.Primary();
            Config.Graphics.ApplyPreset(GraphicsSettings.RecommendedFor(adapter?.Name, adapter?.VramBytes ?? 0));
            Config.Graphics.Initialized = true;
            SaveConfig(later: true);
        }
        Native.Win32.KeepAwake(Config.KeepAwake);
        // Before any page is built: its words and the direction of its layout come from the language.
        Loc.Set(Config.Language);
        Loc.Changed += () => ui.Post(() =>
        {
            Config.Language = Loc.Language;
            SaveConfig(later: true);
        });
        LoadPalette();
        vault = new SessionVault(folders.Session);
        Session = new MimiSession(http, ui, Version);
        // The Code sessions of the Workspace window follow the connection whether or not that window is open.
        codeBoard = new CodeSessionBoard(Session);
        codeChat = new CodeChat(Session);
        Controls.CardControl.OpenCodeSession = ShowCodeSession;
        Controls.CardControl.OpenSideSession = (chatId, sessionId) => OpenChat(chatId, sessionId, null);
        Images = new Images(() => Session.Api);
        Images.SetMemoryBytes(Config.Graphics.ImageCacheBytes);
        GraphicsSettings.Changed += () => Images.SetMemoryBytes(GraphicsSettings.Current.ImageCacheBytes);
        toasts = new Toasts();
        toasts.Opened += chatId => ui.Post(() =>
        {
            ShowWindow();
            if (chatId is { } id && current is not null) OpenChat(id);
        });
        toasts.Register();
        push.Received += payload => ui.Post(() => _ = NotificationsFromPush());
        push.Start();
        pc = new PcAgentHost(PcLaunch);
        turnUndo = new TurnUndoClient(pc.TurnSend);
        pc.TurnReplied += turnUndo.Received;
        pc.StatusChanged += _ => ui.Post(RefreshTray);
        consents = new ConsentQueue(AskConsent, () => Win32.DismissAsk(Loc.T(ConsentTitle)), (id, said) => pc.Answer(id, said));
        pc.Consent += request => ui.Post(() => consents.Add(request));
        // From the agent's reader thread, not the UI thread: the UI thread is the one stuck inside the box.
        pc.ConsentCancelled += id => consents.Cancel(id);
        pc.JobsChanged += () => ui.Post(RefreshTray);
        pc.RememberedChanged += () => ui.Post(RefreshTray);

        window = new MainWindow(this);
        Session.AttentionChanged += () => ui.Post(window.RefreshAttention);
        connect = new ConnectViewModel(Session.Api) { CanUseLocal = localLaunch is not null };
        connect.Done += signedIn => ui.Post(() => OnSignedIn(signedIn));
        chatList = new ChatListViewModel(Session);
        chat = new ChatViewModel(Session);
        chatListView = new ChatListView(chatList);
        chatListView.Open += OpenChat;
        chatListView.Navigate += Navigate;
        // งานแรกของหน้าแชตว่าง (งาน 5): การ์ดงานเปิดแชตพร้อมข้อความ (ไม่ส่งแทน) ปุ่มเล็กพาไปตัวช่วยตั้งค่า
        chatListView.JobChosen += OpenJobDraft;
        chatListView.SetupRequested += ShowSetup;
        chatList.OpenRequested += OpenChat;
        chatView = new ChatView(chat, () => window.Handle);
        // The chat's stop button, its menu and the auto-read switch all stop the same reading.
        chatView.StopReading += () => speaker?.Stop();
        stageData = new StageData(Session);
        chat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatViewModel.Title))
            {
                window.SetTitle(chat.Title);
                window.RefreshAttention();
            }
            // A stop also ends an answer being read aloud.
            if (e.PropertyName == nameof(ChatViewModel.Stopping) && chat.Stopping) speaker?.Stop();
        };
        chat.Sound += Sounds.Play;
        chat.SpeakRequested += (text, style, agent) =>
        {
            try
            {
                if (speaker is null)
                {
                    speaker = new Speaker(Session, message => ui.Post(() => chat.Error = Loc.T("app.could_not_read_aloud", ("message", message))));
                    // Reading comes and goes off the UI thread: the chat's stop button follows it there.
                    speaker.ReadingChanged += value => ui.Post(() => chatView.SetReading(value));
                }
                speaker.Say(text, style, agent);
            }
            catch (Exception error)
            {
                chat.Error = Loc.T("app.could_not_read_aloud", ("message", error.Message));
            }
        };
        settingsView = new SettingsView(this);
        chatView.Attach(this, stageData, folders.Cache);
        var search = new SearchViewModel(Session);
        search.OpenRequested += (chatId, sessionId, messageId) => OpenChat(chatId, sessionId, messageId);
        searchView = new SearchView(search);
        inbox = new InboxViewModel(Session, () => windowActive && window.Showing && window.CurrentPage == Page.Chat && chat.ChatId != 0 ? chat.ChatId : null);
        inbox.OpenRequested += id => OpenChat(id);
        inbox.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InboxViewModel.Unread)) window.InboxUnread(inbox.Unread, inbox.Badge);
        };
        window.AddPage(Page.Connect, new ConnectView(connect, StartLocalCore));
        window.AddPage(Page.Chats, chatListView);
        window.AddPage(Page.Chat, chatView);
        window.AddPage(Page.Search, searchView);
        window.AddPage(Page.Inbox, new InboxView(inbox));
        lookups = new Lookups(Session);
        foreach (var (page, tabs, id) in new[]
        {
            (Page.Agents, (IReadOnlyList<PageTab>)[Catalog.AgentPage], "AgentsPage"),
            (Page.Hub, Catalog.HubTabs, "HubPage"),
            (Page.Workflows, [Catalog.WorkflowPage], "WorkflowsPage"),
            (Page.Overseer, [Catalog.OverseerPage], "OverseerPage"),
            (Page.MimiSettings, Catalog.SettingsTabs, "MimiSettingsPage"),
        })
        {
            var view = new ManagePage(Session, lookups, () => window.Handle, tabs, id, menu: page == Page.MimiSettings) { ModelCache = Path.Combine(folders.Cache, "models") };
            managed[page] = view;
            window.AddPage(page, view);
        }
        // A workflow opens in the editor (canvas + node forms), not in a form.
        workflowEditor = new WorkflowEditor(Session, lookups);
        window.AddPage(Page.WorkflowEditor, workflowEditor);
        workflowEditor.Closed += () => ShowManage(Page.Workflows);
        managed[Page.Workflows].Opener = (def, row) =>
        {
            if (def.Key != "workflows") return false;
            ShowWorkflowEditor(row?.Item);
            return true;
        };
        setup = new SetupWizard(this, Session, lookups);
        window.AddPage(Page.Setup, setup);
        setup.Closed += ShowChats;
        helpView = new HelpView(ShowHelpPage);
        window.AddPage(Page.Help, helpView);
        Session.Raw += (type, json) =>
        {
            // The first start that cannot chat yet opens the wizard once (feature-setup.js), unless it was done on any device.
            if (type != "settings" || setupOffered || current is null || Session.UiValue("mimi.setupDone") == "1") return;
            if (json.TryGetProperty("settings", out var view) && view.TryGetProperty("ready", out var ready) && ready.ValueKind == System.Text.Json.JsonValueKind.False)
            {
                setupOffered = true;
                if (window.CurrentPage is Page.Chats) ShowSetup();
            }
        };
        // Settings as the web has it: a menu of nine cards. The native parts sit on their pages: the account card on
        // the account page, the look of the app on "หน้าตาและภาษา", this computer on the system page.
        var settings = managed[Page.MimiSettings];
        settings.AddSection("account", SettingsSections.Account(this));
        settings.AddSection("appearance", SettingsSections.Appearance(this));
        settings.AddSection("graphics", SettingsSections.Graphics(this));
        settings.AddSectionBelow("defaults", SettingsSections.Coding(this));
        settings.AddSectionBelow("defaults", SettingsSections.HubShortcut(this));
        settings.AddSection("system", settingsView);
        settings.MenuLead = () => Loc.T("app.press_save_after_editing_app_v", ("version", Version), ("server", (Session.Server is null ? "" : Loc.T("common.api_server", ("coreApi", Session.CoreApi)))));
        settings.MenuActions = (() => _ = SettingsSections.ShowCredits(this), ShowSetup);
        Session.Raw += (type, json) =>
        {
            // The language is the account's too (mimi.lang): English on the phone is English here.
            if (type is "welcome" or "ui" && Session.UiValue("mimi.lang") is { Length: > 0 } language) Loc.Set(language);
            // The theme is the account's (mimi.theme, shared by its devices).
            if (type is "welcome" or "ui" && Session.UiValue("mimi.theme") is "light" or "dark" && Session.UiValue("mimi.theme") != Config.Theme)
            {
                Config.Theme = Session.UiValue("mimi.theme")!;
                SaveConfig(later: true);
                ApplyTheme();
            }
        };

        Session.StateChanged += OnSocketState;
        Session.Frame += OnFrame;
        Session.ChatsChanged += RefreshTray;

        tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Mimi.ico"), BuildMenu);
        tray.Clicked += () => ui.Post(() =>
        {
            // The real foreground decides, not a remembered flag: a visible window that sits
            // behind another app must come forward, and a minimised one must restore.
            var foreground = Native.Win32.GetForegroundWindow() == window.Handle;
            if (window.Showing && foreground && !window.Minimized) window.Hide();
            else ShowWindow();
        });
        tray.ScreenLocked += () => ui.Post(() =>
        {
            if (current is not null && Config.AutoLockMinutes > 0) _ = SignOut("locked");
        });
        instance.Activated += (_, activation) =>
        {
            if (activation.Kind != ExtendedActivationKind.Push) ui.Post(ShowWindow);
        };

        // Auto-lock: off unless chosen (remote.cjs: checked every 30 s).
        lockTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        lockTimer.Interval = TimeSpan.FromSeconds(30);
        lockTimer.Tick += (_, _) =>
        {
            if (current is not null && Config.AutoLockMinutes > 0 && Win32.IdleTime() >= TimeSpan.FromMinutes(Config.AutoLockMinutes)) _ = SignOut("locked");
        };
        lockTimer.Start();

        Start();
        if (!background) ShowWindow();

        if (UpdateRepo is not null)
        {
            var updates = DispatcherQueue.GetForCurrentThread().CreateTimer();
            updates.Interval = TimeSpan.FromHours(6);
            updates.Tick += (_, _) => _ = CheckForUpdate();
            updates.Start();
            _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => ui.Post(() => _ = CheckForUpdate()), TaskScheduler.Default);
        }
    }

    // ---------- text right-click menu (Cut / Copy / Paste / Select all, like the Electron window) ----------

    /// <summary>
    /// App.xaml gives every TextBox, RichEditBox, PasswordBox, TextBlock and RichTextBlock this flyout as
    /// ContextFlyout. The items are built when it opens, from the control it opened on, so one menu serves
    /// all inputs without touching each of the ~40 places that create one.
    /// </summary>
    private void OnTextMenuOpening(object? sender, object args)
    {
        if (sender is not MenuFlyout menu) return;
        menu.Items.Clear();
        var target = menu.Target ?? FocusManager.GetFocusedElement() as FrameworkElement;
        switch (target)
        {
            case TextBox box:
                AddInputItems(menu,
                    TextContextMenu.ForInput(secret: false, box.IsReadOnly, box.SelectionLength > 0, box.Text.Length > 0, box.CanUndo, box.CanRedo),
                    action =>
                    {
                        switch (action)
                        {
                            case TextAction.Undo: box.Undo(); break;
                            case TextAction.Redo: box.Redo(); break;
                            case TextAction.Cut: box.CutSelectionToClipboard(); break;
                            case TextAction.Copy: box.CopySelectionToClipboard(); break;
                            case TextAction.Paste: box.PasteFromClipboard(); break;
                            case TextAction.SelectAll: box.SelectAll(); break;
                        }
                    });
                return;
            case PasswordBox password: // never offer Copy/Cut of a secret, but pasting works
                AddInputItems(menu,
                    TextContextMenu.ForInput(secret: true, readOnly: false, hasSelection: false, password.Password.Length > 0, canUndo: false, canRedo: false),
                    action =>
                    {
                        if (action is TextAction.Paste) password.PasteFromClipboard();
                        else password.SelectAll();
                    });
                return;
            case RichEditBox rich:
                var range = rich.TextDocument.Selection;
                AddInputItems(menu,
                    TextContextMenu.ForInput(secret: false, rich.IsReadOnly, range.Length != 0, hasText: true, rich.TextDocument.CanUndo(), rich.TextDocument.CanRedo()),
                    action =>
                    {
                        switch (action)
                        {
                            case TextAction.Undo: rich.TextDocument.Undo(); break;
                            case TextAction.Redo: rich.TextDocument.Redo(); break;
                            case TextAction.Cut: range.Cut(); break;
                            case TextAction.Copy: range.Copy(); break;
                            case TextAction.Paste: range.Paste(0); break; // TextSetOptions.None
                            case TextAction.SelectAll: range.SetRange(0, int.MaxValue); break;
                        }
                    });
                return;
        }
        var selected = "";
        Action? selectAll = null;
        switch (target)
        {
            case TextBlock block when block.IsTextSelectionEnabled:
                selected = block.SelectedText;
                selectAll = block.SelectAll;
                break;
            case RichTextBlock richBlock when richBlock.IsTextSelectionEnabled:
                selected = richBlock.SelectedText;
                selectAll = richBlock.SelectAll;
                break;
        }
        if (selected.Length > 0) menu.Items.Add(TextMenuItem(Loc.Key("common.copy"), () => PutOnClipboard(selected)));
        if (selectAll is not null) menu.Items.Add(TextMenuItem(Loc.Key("common.select_all"), selectAll));
        if (menu.Items.Count == 0) menu.Hide(); // labels with no selection: no menu at all
    }

    private static void AddInputItems(MenuFlyout menu, IReadOnlyList<(TextAction Action, bool Enabled)> items, Action<TextAction> run)
    {
        foreach (var (action, enabled) in items)
        {
            // A line between undo / redo, the clipboard, and select all.
            if (menu.Items.Count > 0 && (action is TextAction.SelectAll || (action is TextAction.Cut && menu.Items.Count == 2))) menu.Items.Add(new MenuFlyoutSeparator());
            var item = TextMenuItem(action switch
            {
                TextAction.Undo => Loc.Key("common.undo"),
                TextAction.Redo => Loc.Key("common.redo"),
                TextAction.Cut => Loc.Key("common.cut"),
                TextAction.Copy => Loc.Key("common.copy"),
                TextAction.Paste => Loc.Key("common.paste"),
                _ => Loc.Key("common.select_all"),
            }, () => run(action));
            item.IsEnabled = enabled;
            menu.Items.Add(item);
        }
    }

    private static MenuFlyoutItem TextMenuItem(TextKey key, Action action)
    {
        var item = new MenuFlyoutItem { Text = Loc.T(key) };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>False (and a short notice) when another program holds the clipboard.</summary>
    internal static bool PutOnClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Instance?.Toast(Loc.T("chat.could_not_copy"));
            return false;
        }
    }

    // ---------- signing in and out ----------

    // ---------- the core on this computer (LocalCore, packages/core/src/app/native-host.ts) ----------

    private readonly LocalCore localCore = new();
    private readonly LocalCore.Launch? localLaunch = LocalCore.Find(AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "node", "node.exe"));
    private string localAddress = "";

    /// <summary>Starts the core on this computer (once); its address is remembered so signing in to it keeps it starting with the app.</summary>
    internal async Task<LocalCoreReady> StartLocalCore()
    {
        if (localLaunch is null) throw new InvalidOperationException(Loc.T("app.this_installation_has_no_core_use"));
        var ready = await localCore.Start(localLaunch);
        localAddress = ready.Address;
        return ready;
    }

    /// <summary>The app starts with the core on this computer: start it, then go on with the saved session (or sign in to it again on a new port).</summary>
    private async Task ResumeLocal()
    {
        try
        {
            var ready = await StartLocalCore();
            if (current is not null && current.Server == ready.Address) return; // the socket gets through once the core is up
            ui.Post(() =>
            {
                if (current is not null) Session.End();
                OnSignedIn(new SignedIn(ready.Address, ready.Token, "", Gateway: false, Remember: true, new Health(Ok: true)));
            });
        }
        catch (InvalidOperationException problem)
        {
            ui.Post(() =>
            {
                window.Show(Page.Connect);
                connect.Error = Loc.T("common.could_not_start_the_server_on", ("message", problem.Message));
            });
        }
    }

    private void Start()
    {
        if (Config.LocalServer && localLaunch is not null) _ = ResumeLocal();
        current = Config.Server.Length > 0 ? vault.Load(Config.Server) : null;
        if (current is null)
        {
            // Signed out: no temporary files either (remote.cjs).
            WipeCache();
            window.Show(Page.Connect);
            if (Config.Server.Length > 0) _ = connect.Resume(Config.Server);
            return;
        }
        Begin(current, gateway: current.Username.Length > 0);
    }

    private void Begin(SavedSession session, bool gateway)
    {
        current = session;
        notificationsBaselined = false;
        Session.Begin(session.Server, session.Token, session.Username, gateway, coreApi: 0);
        ShowChats();
        StartPcAgent();
        RefreshTray();
    }

    private void OnSignedIn(SignedIn signedIn)
    {
        Config.Server = signedIn.Server;
        // Signing in to the core this app started keeps it starting with the app; another server ends that.
        Config.LocalServer = localAddress.Length > 0 && signedIn.Server == localAddress;
        SaveConfig();
        var session = new SavedSession(signedIn.Server, signedIn.Token, signedIn.Username, signedIn.Remember);
        vault.Store(session);
        Begin(session, signedIn.Gateway);
    }

    /// <summary>
    /// Ends this device's session and wipes what the app kept for it (all but config.json).
    /// <paramref name="then"/>: "signin" (back at the sign-in page), "connect" (choose another server) or "quit".
    /// </summary>
    internal async Task SignOut(string reason, string then = "signin")
    {
        if (signingOut) return;
        // A lock or an ended session does not wait for an answer: what is on screen goes with the account.
        if (reason is "locked" or "expired") workflowEditor.Discard();
        else if (HoldForUnsaved(() => _ = SignOut(reason, then))) return;
        signingOut = true;
        try
        {
            // Nothing is read aloud for an account that is leaving.
            speaker?.Stop();
            var was = current;
            current = null;
            await pc.Stop();
            // Signed out of the core this app runs: it stops and no longer starts with the app.
            if (Config.LocalServer)
            {
                Config.LocalServer = false;
                SaveConfig(); // at once: otherwise the next start could sign in to it again
                await localCore.Stop();
            }
            if (pushChannel is { } channel)
            {
                try
                {
                    await Session.Api.UnregisterPush(channel);
                }
                catch (Exception error) when (error is MimiHttpException or HttpRequestException or TaskCanceledException)
                {
                    // the server forgets a channel that stops answering
                }
                pushChannel = null;
            }
            push.Stop();
            if (was is not null && Session.Gateway) await Session.Api.Logout(was.Token);
            Session.End();
            chat.Close();
            chat.ForgetUnsent();
            inbox.Clear();
            searchView.ViewModel.Clear();
            vault.Clear();
            Images.Clear();
            toasts.Clear();
            WipeCache();
            if (reason == "locked") toasts.Show(Loc.T("app.mimi_signed_you_out"), Loc.T("app.you_were_idle_longer_than_your"), null);
            if (reason == "expired") toasts.Show(Loc.T("app.mimi_signed_you_out"), Loc.T("app.your_sign_in_expired_or_was"), null);
            if (then == "connect")
            {
                Config.Server = "";
                SaveConfig();
            }
            RefreshTray();
            if (then == "quit")
            {
                Quit();
                return;
            }
            connect.Back();
            window.Show(Page.Connect);
            if (then != "connect" && Config.Server.Length > 0) await connect.Resume(Config.Server);
            if (reason != "locked") ShowWindow();
        }
        finally
        {
            signingOut = false;
        }
    }

    private void WipeCache()
    {
        try
        {
            if (Directory.Exists(folders.Cache)) Directory.Delete(folders.Cache, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // a file still open goes on the next start
        }
    }

    private void OnSocketState(SocketState state)
    {
        window.Connection(state);
        switch (state)
        {
            case SocketState.SignedOut when current is not null:
                _ = SignOut("expired");
                break;
            case SocketState.Online:
                _ = CatchUpNotifications();
                _ = RegisterPush();
                chat.Visible(window.Showing && window.CurrentPage == Page.Chat);
                break;
        }
        RefreshTray();
    }

    // ---------- notifications (push-and-background.md 1.2: tray + socket until WNS) ----------

    private void OnFrame(ServerFrame frame)
    {
        switch (frame)
        {
            case ServerFrame.Notification note:
                if (note.Id is { } id && id > Config.LastNotificationId)
                {
                    Config.LastNotificationId = id;
                    SaveConfig(later: true);
                }
                // Not for the chat the person is looking at.
                if (NotificationRules.ShouldToast(note.Kind, note.ChatId, OpenChatId, windowActive)) toasts.Show(note.Title, MessageFormat.Preview(note.Body, 300), note.ChatId);
                break;
            case ServerFrame.Error error when error.ChatId is { } chatId && !NotificationRules.SeenOnScreen(chatId, OpenChatId, windowActive):
                // A turn that failed in a chat that is not on screen still has to be heard,
                // with the code that says why (the open chat shows it in the log instead).
                toasts.Show(Loc.T("app.failed", ("code", error.Code ?? "E-INTERNAL")), MessageFormat.Preview(error.Message, 300), chatId);
                break;
            case ServerFrame.SecurityAlert:
                toasts.Show(Loc.T("app.mimi_new_sign_in"), Loc.T("app.this_account_was_just_signed_in"), null);
                break;
        }
    }

    private static bool IsPushStart()
    {
        try
        {
            return AppInstance.GetCurrent().GetActivatedEventArgs().Kind == ExtendedActivationKind.Push;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Once per sign-in: when the server (its own keys or the gateway's relay) can push to Windows, make the channel
    /// for its Entra ID app and register it (push-and-background.md 2.2). A server without WNS: nothing changes.
    /// </summary>
    private async Task RegisterPush()
    {
        if (current is null || pushChannel is not null) return;
        try
        {
            var info = await Session.Api.PushInfo();
            if (!info.Wns) return;
            if (!push.Supported) push.Start();
            var channel = await push.Channel(Guid.Parse(info.WnsRemoteId!));
            if (channel is null || current is null) return;
            await Session.Api.RegisterWns(channel, Environment.MachineName, Version);
            pushChannel = channel;
        }
        catch (Exception error) when (error is MimiHttpException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Trace.WriteLine($"push: {error.Message}");
        }
    }

    /// <summary>A push while the socket is away (asleep, reconnecting): fetch what came and show it; with the socket up its frame already did.</summary>
    private async Task NotificationsFromPush()
    {
        if (current is null || Session.Socket.IsOnline) return;
        Session.Socket.Wake();
        await CatchUpNotifications();
    }

    /// <summary>
    /// What came while the socket was gone; the very first time (nothing was ever fetched) only remembers
    /// where things stand. Runs again after every reconnect, so a notification that came while the socket
    /// was down is not lost.
    /// </summary>
    private async Task CatchUpNotifications()
    {
        if (notificationsSyncing) return;
        notificationsSyncing = true;
        try
        {
            var first = Config.LastNotificationId == 0 && !notificationsBaselined;
            var items = await Session.Api.NotificationsAfter(Config.LastNotificationId);
            foreach (var item in items)
            {
                if (!first && NotificationRules.ShouldToast(item.Kind, item.ChatId, OpenChatId, windowActive, item.Read)) toasts.Show(item.Title, MessageFormat.Preview(item.Body, 300), item.ChatId);
            }
            if (items.Count > 0) Config.LastNotificationId = Math.Max(Config.LastNotificationId, items.Max(item => item.Id));
            SaveConfig(later: true);
            notificationsBaselined = true;
        }
        catch (Exception error) when (error is MimiHttpException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
        }
        finally
        {
            notificationsSyncing = false;
        }
    }

    // ---------- unsaved work ----------

    private bool askingToLeave;

    /// <summary>
    /// Every way off the workflow editor goes through here (the header, the menu, Ctrl+K, a notification, the tray,
    /// signing out, quitting). True = stay: the editor holds unsaved changes, the person is asked, and
    /// <paramref name="then"/> runs again after "leave without saving".
    /// </summary>
    private bool HoldForUnsaved(Action then)
    {
        if (window.CurrentPage != Page.WorkflowEditor || !workflowEditor.Unsaved) return false;
        if (!askingToLeave) _ = AskToLeave(then);
        return true;
    }

    private async Task AskToLeave(Action then)
    {
        askingToLeave = true;
        try
        {
            window.ShowAndFocus(); // asked from the tray or a notification, the window may be hidden
            if (!await workflowEditor.CanLeave()) return;
        }
        catch (Exception error)
        {
            // Another dialog of the editor is open: only one can be, so stay where the work is.
            Trace.WriteLine($"leave: {error.Message}");
            return;
        }
        finally
        {
            askingToLeave = false;
        }
        workflowEditor.Discard();
        then();
    }

    // ---------- pages ----------

    internal void ShowWindow()
    {
        window.ShowAndFocus();
        if (window.CurrentPage == Page.Chat) chatView.FocusComposer();
    }

    internal void WindowVisibilityChanged(bool visible)
    {
        chat.Visible(visible && window.CurrentPage == Page.Chat);
        if (!visible) chatView.StopRecordingAndKeep(); // a hidden window must not keep the microphone on
        ForwardStageShowing();
    }

    internal void WindowActiveChanged(bool active)
    {
        windowActive = active;
        if (active && current is not null) Session.Socket.Wake();
        ForwardStageShowing();
    }

    /// <summary>A page switch (MainWindow.Show): the stage follows whether the chat is the page on screen.</summary>
    internal void PageChanged(Page page) => ForwardStageShowing();

    /// <summary>
    /// WP4 S3/3D: the stage's breath and the VRM view draw only while the chat can actually be seen —
    /// window shown, active (a covered window is deactivated by the window it hides under) and the
    /// chat page current. Minimised counts as not shown.
    /// </summary>
    private void ForwardStageShowing()
    {
        var showing = windowActive && window.Showing && window.CurrentPage == Page.Chat;
        chatView?.SetStageShowing(showing);
    }

    /// <summary>Ctrl+N: a new session of the open chat; anywhere else, the list with its "new chat" picker open.</summary>
    internal void StartNewChat()
    {
        if (window.CurrentPage == Page.Chat && chat.ChatId != 0)
        {
            chat.NewSession();
            return;
        }
        ShowChats();
        if (window.CurrentPage == Page.Chats) chatListView.ChooseAgent();
    }

    internal void ShowChats()
    {
        if (HoldForUnsaved(ShowChats)) return;
        // Signed out there is no chat list to go back to: the way forward is the sign-in screen.
        if (current is null)
        {
            window.Show(Page.Connect);
            return;
        }
        if (window.CurrentPage == Page.Chat) chat.Close();
        chatView.CloseSettings();
        chatList.Refresh();
        window.Show(Page.Chats);
        ApplyTheme();
    }

    internal void ShowWorkflowEditor(System.Text.Json.JsonElement? workflow)
    {
        if (current is null || HoldForUnsaved(() => ShowWorkflowEditor(workflow))) return;
        window.Show(Page.WorkflowEditor, workflow is { } flow && flow.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } shown ? shown : Loc.T("common.automation"));
        workflowEditor.Open(workflow);
        ApplyTheme();
    }

    /// <summary>The header's back button: from a page to where it was opened from (the chat list, the workflow list).</summary>
    internal void Back()
    {
        switch (window.CurrentPage)
        {
            case Page.WorkflowEditor:
                if (HoldForUnsaved(Back)) return;
                ShowManage(Page.Workflows);
                managed[Page.Workflows].Refresh();
                break;
            case Page.Chat when chatView.SettingsBack():
                // from the chat's settings page, one step back towards the chat
                break;
            case Page.Hub when managed[Page.Hub].Back():
                // from a part of the hub to its cards (narrow window)
                break;
            case Page.MimiSettings when managed[Page.MimiSettings].Back():
                // from a page of the settings to the list of cards
                break;
            case Page.Help:
                BackFromHelp();
                break;
            default:
                ShowChats();
                break;
        }
    }

    /// <summary>A page from the chat list's nav.</summary>
    private void Navigate(string key)
    {
        switch (key)
        {
            case "chat":
                ShowChats();
                break;
            case "search":
                ShowSearch();
                break;
            case "overseer":
                _ = ChatWithOverseer();
                break;
            case "agents":
                ShowManage(Page.Agents);
                break;
            case "hub":
                ShowManage(Page.Hub);
                break;
            case "workflows":
                ShowManage(Page.Workflows);
                break;
            case "workspace":
                ShowWorkspace();
                break;
            case "settings":
                ShowSettings();
                break;
            case "help":
                ShowHelp();
                break;
        }
    }

    /// <summary>True (and a notice that says so) when nobody is signed in: a button that needs a server never just does nothing.</summary>
    private bool NeedsSignIn()
    {
        if (current is not null) return false;
        toasts.Show(Loc.T("app.not_signed_in"), Loc.T("app.sign_in_first_to_use_this"), null);
        return true;
    }

    internal void ShowSetup() => ShowSetupAt(0, null);

    private void ShowSetupAt(int step, string? job)
    {
        if (NeedsSignIn() || HoldForUnsaved(() => ShowSetupAt(step, job))) return;
        if (window.CurrentPage == Page.Chat) chat.Close();
        window.Show(Page.Setup);
        setup.Open(step, job);
        ApplyTheme();
    }

    /// <summary>
    /// ปิดท้ายตัวช่วยตั้งค่ากับการ์ดงานของหน้าแชตว่าง (งาน 5): แชตตัวต่อตัวกับผู้ช่วยเปิดขึ้นพร้อมข้อความในช่องพิมพ์
    /// ตัวช่องเรียงท้ายข้อความ — ผู้ใช้ตรวจแล้วกดส่งเอง ไม่มี chat-send อัตโนมัติจากที่นี่
    /// </summary>
    internal async void StartJobChat(string agent, string text)
    {
        chatList.NewChat(agent);
        for (var tries = 0; tries < 60; tries++)
        {
            await Task.Delay(150);
            if (window.CurrentPage == Page.Chat && chat.ChatId != 0 && chat.Chat?.AgentNames.Contains(agent) == true)
            {
                chatView.PrefillComposer(text);
                return;
            }
        }
        ShowChats();
    }

    /// <summary>
    /// การ์ดงานถูกเลือก (ChatListView.JobChosen): ถ้าเชื่อมผู้ให้บริการแล้ว หาผู้ช่วยของงานนี้ (มีไม่พอก็สร้างจากแบบตั้งต้น
    /// ของงาน) แล้วเปิดแชตพร้อมข้อความของงานในช่องพิมพ์ — ยังไม่พร้อมก็บอกทางออกพร้อมปุ่มไปขั้น 0 ของตัวช่วยตั้งค่า ไม่ใช่หน้าเงียบ
    /// </summary>
    internal async void OpenJobDraft(string key)
    {
        if (current is null || FirstJobs.Of(key) is not { } job) return;
        try
        {
            var settings = await Session.Ask(ClientFrames.Simple("settings-get"), "settings", "settings-get");
            if (!settings.At("settings").B("ready"))
            {
                await JobsNotReady();
                return;
            }
            var (agent, needsFolder) = await JobAgent(job);
            if (agent is null)
            {
                if (needsFolder) await JobNeedsFolder(job);
                else await JobsNotReady();
                return;
            }
            StartJobChat(agent, job.DraftText);
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or System.Text.Json.JsonException)
        {
            await JobsNotReady();
        }
    }

    /// <summary>
    /// ใครทำงานนี้: ผู้ช่วยที่มาจากแบบของงาน → ผู้ช่วยหลัก → ตัวแรก — ยังไม่มีเลยก็สร้างจากแบบ (agent-presets + agent-save เดิม)
    /// งานที่แบบต้องมีโฟลเดอร์ (จัดไฟล์) ไม่สร้างเองและไม่ยกให้ผู้ช่วยอื่น: คืน NeedsFolder ให้ผู้ใช้ไปเลือกโฟลเดอร์
    /// </summary>
    private async Task<(string? Agent, bool NeedsFolder)> JobAgent(FirstJob job)
    {
        var reply = await Session.Ask(ClientFrames.Simple("agent-presets"), "agent-presets", "agent-presets");
        var preset = reply.A("presets").FirstOrDefault(entry => entry.S("id") == job.PresetId);
        if (preset.ValueKind == System.Text.Json.JsonValueKind.Object && PresetAgents.Needs(preset).Length > 0)
        {
            var listed = await Session.Ask(ClientFrames.Simple("agents-list"), "agents", "agents-list");
            var suited = PresetAgents.ForFolderWork(preset, listed.A("agents"));
            return (suited, suited is null);
        }
        var known = Session.Agents.Values.Where(agent => agent.Name != "overseer").ToList();
        var presetName = preset.S("name");
        if (known.FirstOrDefault(agent => agent.Name == presetName) is { } fromPreset) return (fromPreset.Name, false);
        if (known.Count > 0) return (Session.DefaultAgent is { Length: > 0 } && Session.DefaultAgent != "overseer" ? Session.DefaultAgent : known[0].Name, false);
        if (preset.ValueKind != System.Text.Json.JsonValueKind.Object) return (null, false);
        // สร้างเหมือนตัวช่วยตั้งค่า: ชื่อภายในเป็น slug จากชื่อที่แสดง (งาน 4) ซ้ำได้เติม -2, -3
        var shown = preset.S("displayName");
        var name = AgentSlug.Unique(AgentSlug.Slug(shown, presetName), Session.Agents.Keys.Append("overseer"));
        await Session.Ask(ClientFrames.Json("agent-save", new JsonObject { ["agent"] = PresetAgents.View(preset, name, shown) }), "agents", "agent-save");
        return (name, false);
    }

    /// <summary>งานนี้ต้องมีผู้ช่วยที่เลือกโฟลเดอร์แล้ว: พาไปขั้น "งานแรก" ของตัวช่วยตั้งค่าที่เลือกงานนี้ไว้</summary>
    private async Task JobNeedsFolder(FirstJob job)
    {
        if (DialogRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = root,
            RequestedTheme = Services.Theme.Element,
            Title = Loc.T("app.choose_a_folder_before_starting_this"),
            Content = new TextBlock { Text = Loc.T("app.the_job_needs_an_assistant_you", ("title", job.Title)), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.T("app.choose_a_folder"),
            CloseButtonText = Loc.T("common.close"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) ShowSetupAt(1, job.Key);
    }

    /// <summary>ยังเริ่มงานไม่ได้ (ยังไม่ได้เชื่อมผู้ให้บริการ): บอกเหตุพร้อมปุ่มไปขั้น 0 ของตัวช่วยตั้งค่า — หน้าแชตยังอยู่เบื้องหลัง ไม่ปิด ไม่ throw</summary>
    private async Task JobsNotReady()
    {
        if (DialogRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = root,
            RequestedTheme = Services.Theme.Element,
            Title = Loc.T("app.this_job_cannot_start_yet"),
            Content = new TextBlock { Text = Loc.T("app.connect_a_provider_first_then_come"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.T("app.set_up_3_steps"),
            CloseButtonText = Loc.T("common.close"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) ShowSetup();
    }

    private Workspace? workspace;
    private CodeSessionBoard codeBoard = null!;
    private CodeChat codeChat = null!;

    /// <summary>The Workspace window: files, a browser and a terminal (packages/desktop/workspace.cjs).</summary>
    internal void ShowWorkspace()
    {
        if (workspace is null)
        {
            // The real-browser mode of the Workspace pane keeps its own profile per account (SessionVault).
            workspace = new Workspace(Config, () => SaveConfig(later: true), SendToChat,
                () => folders.WorkspaceBrowserDir(Config.Server, current?.Username ?? "local"), lookups,
                tab =>
                {
                    ShowHub(tab);
                    window.Activate();
                },
                codeBoard, codeChat,
                () =>
                {
                    ShowSettings();
                    window.Activate();
                }, turnUndo);
            workspace.Closed += (_, _) => workspace = null;
        }
        workspace.Activate();
    }

    /// <summary>The Workspace window with one coding session open.</summary>
    internal void ShowCodeSession(long id)
    {
        ShowWorkspace();
        workspace?.OpenCode(id);
    }

    /// <summary>Opens the Workspace with words from a chat waiting in its message box (not sent).</summary>
    internal void StartInWorkspace(string words)
    {
        ShowWorkspace();
        workspace?.StartFromChat(words);
    }

    /// <summary>
    /// The Workspace's drawing goes to the open chat as an attachment waiting for a caption (main.cjs sendImageToChat);
    /// false when no chat is open.
    /// </summary>
    private async Task<bool> SendToChat(byte[] png, string name)
    {
        if (current is null || chat.ChatId == 0) return false;
        if (window.CurrentPage != Page.Chat) window.Show(Page.Chat);
        ShowWindow();
        await chatView.SendPicture(png, name);
        chatView.FocusComposer();
        return true;
    }

    // ---------- the look (Services/Theme.cs) ----------

    /// <summary>The theme the open chat asks for, or null (the app's).</summary>
    internal string? ChatThemeOverride => window.CurrentPage == Page.Chat && chat.ChatId != 0 ? Config.Look(chat.ChatId).Theme : null;

    // A chat that asks for dark or light gets that built-in theme; otherwise the chosen theme file, if it works.
    internal void ApplyTheme() => Services.Theme.Apply(ChatThemeOverride ?? Config.Theme, window.RootElement, window.AppWindow,
        ChatThemeOverride is null ? palette : null);

    /// <summary>The theme files the app can use, and those it refuses with the reason.</summary>
    internal ThemeFolder Themes() => ThemePalette.Load(folders.ThemesDir);

    private void LoadPalette() => palette = Config.Palette.Length == 0 ? null : Themes().Themes.FirstOrDefault(theme => theme.Id == Config.Palette);

    /// <summary>Reads the chosen theme file again (it was added, changed or removed) and shows the result.</summary>
    internal void ReloadThemes()
    {
        LoadPalette();
        ApplyTheme();
    }

    /// <summary>A theme from a file, for this computer; the account's dark or light stays as it is.</summary>
    internal void SetPalette(ThemePalette theme)
    {
        Config.Palette = theme.Id;
        SaveConfig();
        palette = theme;
        ApplyTheme();
    }

    internal void OpenThemesFolder()
    {
        Directory.CreateDirectory(folders.ThemesDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folders.ThemesDir) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>The chat switched to the full-window character screen (or back): the window header follows.</summary>
    internal void ChatSoloChanged(bool solo) => window.SetChatSolo(solo);

    internal void SetAppTheme(string theme)
    {
        Config.Theme = theme == "light" ? "light" : "dark";
        Config.Palette = "";
        palette = null;
        SaveConfig();
        if (current is not null) Session.SetUi("mimi.theme", Config.Theme);
        ApplyTheme();
    }

    /// <summary>A setting of the look changed (app-wide or the open chat's).</summary>
    internal void LookChanged()
    {
        SaveConfig(later: true);
        ApplyTheme();
        chatView.ApplyLook();
    }

    /// <summary>Opens the direct chat with this agent, starting one when there is none (the web's "ทักแชต").</summary>
    internal void ChatWithAgent(string name) => chatList.NewChat(name);

    internal void OpenChat(long chatId) => OpenChat(chatId, null, null);

    /// <summary>A short note in the corner (for a control that has no status line of its own).</summary>
    internal void Toast(string title) => toasts.Show(title, "", null);

    /// <summary>Opens a chat with text ready to send. What the person had already typed there stays.</summary>
    internal void OpenChatWithDraft(long chatId, string text)
    {
        OpenChat(chatId);
        // Suggested text (skill-try, workspace) only lands in the composer when the person wants it.
        if (Session.UiValue("mimi.suggestReplies") == "0") return;
        if (chat.ChatId == chatId && !chat.Suggest(text)) toasts.Show(Loc.T("app.there_is_unsent_text_in_this"), Loc.T("app.it_was_not_overwritten_the_request", ("text", text)), null);
    }

    /// <summary>Opens a chat; with a session and message (a search hit) it shows that session scrolled to the message.</summary>
    internal void OpenChat(long chatId, long? sessionId, long? messageId)
    {
        if (current is null || HoldForUnsaved(() => OpenChat(chatId, sessionId, messageId))) return;
        // Another chat starts: what was being read in the old one ends.
        speaker?.Stop();
        window.Show(Page.Chat, Session.Chats.FirstOrDefault(item => item.Id == chatId) is { } found ? Session.ChatTitle(found) : Loc.T("common.chat"));
        chat.Open(chatId, sessionId, messageId);
        ApplyTheme();
        chatView.ApplyLook();
        chatView.FocusComposer();
    }

    internal void ShowSearch()
    {
        if (current is null)
        {
            toasts.Show(Loc.T("app.not_signed_in"), Loc.T("app.sign_in_first_to_search"), null);
            return;
        }
        if (HoldForUnsaved(ShowSearch)) return;
        if (window.CurrentPage == Page.Chat) chat.Close();
        window.Show(Page.Search);
        searchView.FocusField();
    }

    /// <summary>Agent, Hub, Workflow, Overseer or Mimi's settings: the management pages.</summary>
    internal void ShowManage(Page page)
    {
        if (current is null || !managed.TryGetValue(page, out var view))
        {
            NeedsSignIn();
            return;
        }
        if (HoldForUnsaved(() => ShowManage(page))) return;
        if (window.CurrentPage == Page.Chat) chat.Close();
        window.Show(page);
        view.Showing();
        ApplyTheme();
    }

    /// <summary>Opens (or starts) the chat with the AI Overseer, once it has a model.</summary>
    internal async Task ChatWithOverseer()
    {
        if (NeedsSignIn()) return;
        try
        {
            var answer = await Session.Ask(ClientFrames.Simple("overseer-get"), "overseer", "overseer-get");
            var overseer = answer.GetProperty("overseer");
            if (!overseer.TryGetProperty("configured", out var ready) || ready.ValueKind != System.Text.Json.JsonValueKind.True)
            {
                ShowManage(Page.Overseer);
                return;
            }
            chatList.NewChat(overseer.GetProperty("name").GetString() ?? "overseer");
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or KeyNotFoundException)
        {
            ShowManage(Page.Overseer);
        }
    }

    internal void ShowInbox()
    {
        if (current is null)
        {
            toasts.Show(Loc.T("app.not_signed_in"), Loc.T("app.sign_in_first_to_see_notifications"), null);
            return;
        }
        if (HoldForUnsaved(ShowInbox)) return;
        if (window.CurrentPage == Page.Chat) chat.Close();
        window.Show(Page.Inbox);
    }

    /// <summary>Where dialogs of the settings (Credits) are shown.</summary>
    internal Microsoft.UI.Xaml.XamlRoot? DialogRoot => window.DialogRoot;

    /// <summary>The Hub at one of its tabs (models, skills, nodes, triggers, accounts…).</summary>
    internal void ShowHub(string tab)
    {
        if (NeedsSignIn() || HoldForUnsaved(() => ShowHub(tab))) return;
        ShowManage(Page.Hub);
        managed[Page.Hub].SelectKey(tab);
    }

    /// <summary>Settings: the menu of cards, or straight to one page (account, profile, prefs, appearance, memory, providers, defaults, system, backup).</summary>
    internal void ShowSettings(string tab = "")
    {
        // Settings open even before signing in: the cards of this machine (appearance, this computer, the account's
        // sign-out) work without a server, and the rest waits behind the page's offline banner instead of nothing
        // happening at all — which is what a click on a dead button used to look like.
        if (HoldForUnsaved(() => ShowSettings(tab))) return;
        if (current is not null && window.CurrentPage == Page.Chat) chat.Close();
        window.Show(Page.MimiSettings);
        settingsView.Refresh();
        managed[Page.MimiSettings].SelectKey(tab);
        ApplyTheme();
    }

    /// <summary>The guide topic for a page — what the header "?" button opens.</summary>
    private static string HelpTopicFor(Page page) => page switch
    {
        Page.Connect => "connect",
        Page.Chats => "chats",
        Page.Chat => "chat",
        Page.Search => "alerts",
        Page.Inbox => "alerts",
        Page.Agents => "agents",
        Page.Hub => "hub",
        Page.Workflows or Page.WorkflowEditor => "workflows",
        Page.Overseer => "overseer",
        Page.MimiSettings => "settings",
        Page.Setup => "start",
        _ => "start",
    };

    /// <summary>
    /// The user guide (Page.Help): with no topic it opens at the current page's topic, which is how the
    /// header "?" reaches it from every page. The page it came from is remembered, so Back returns there
    /// (a chat reopens at the same chat). Works signed out too — the guide explains signing in.
    /// </summary>
    internal void ShowHelp(string? topic = null)
    {
        if (HoldForUnsaved(() => ShowHelp(topic))) return;
        var from = window.CurrentPage;
        if (from != Page.Help)
        {
            helpReturn = from;
            helpReturnChat = from == Page.Chat && chat.ChatId != 0 ? chat.ChatId : null;
            if (from == Page.Chat) chat.Close();
        }
        window.Show(Page.Help);
        helpView.Open(topic ?? HelpTopicFor(from != Page.Help ? from : helpReturn ?? Page.Chats));
        ApplyTheme();
    }

    /// <summary>Back from the guide: to the page it was opened from (the chat reopens at the same chat).</summary>
    private void BackFromHelp()
    {
        var back = helpReturn;
        helpReturn = null;
        switch (back)
        {
            case Page.Chat when helpReturnChat is { } chatId:
                helpReturnChat = null;
                OpenChat(chatId);
                break;
            case Page.Search:
                ShowSearch();
                break;
            case Page.Inbox:
                ShowInbox();
                break;
            case Page.Agents or Page.Hub or Page.Workflows or Page.Overseer or Page.MimiSettings:
                ShowManage(back.Value);
                break;
            case Page.Setup:
                ShowSetup();
                break;
            case Page.Connect when current is null:
                window.Show(Page.Connect);
                break;
            default:
                ShowChats();
                break;
        }
    }

    /// <summary>Where a guide topic's "open page" button goes ("hub:models" is the Hub at one tab).</summary>
    private void ShowHelpPage(string key)
    {
        var parts = key.Split(':', 2);
        switch (parts[0])
        {
            case "hub":
                if (parts.Length > 1) ShowHub(parts[1]);
                else ShowManage(Page.Hub);
                break;
            case "agents": ShowManage(Page.Agents); break;
            case "workflows": ShowManage(Page.Workflows); break;
            case "overseer": ShowManage(Page.Overseer); break;
            case "settings": ShowSettings(); break;
            case "workspace": ShowWorkspace(); break;
            case "setup": ShowSetup(); break;
            case "inbox": ShowInbox(); break;
            case "search": ShowSearch(); break;
            case "chats": ShowChats(); break;
            default: ShowChats(); break;
        }
    }

    internal void SetOnTop(bool onTop)
    {
        Config.Window.OnTop = onTop;
        window.SetOnTop(onTop);
        SaveConfig();
    }

    internal void SaveConfig(bool later = false)
    {
        void Write()
        {
            try
            {
                Config.Write(folders.Config);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // not being able to remember a window size is no reason to stop
            }
        }
        if (!later)
        {
            saveTimer?.Stop();
            Write();
            return;
        }
        saveTimer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(400);
        saveTimer.IsRepeating = false;
        saveTimer.Tick -= OnSaveTick;
        saveTimer.Tick += OnSaveTick;
        saveTimer.Start();
    }

    private void OnSaveTick(DispatcherQueueTimer sender, object args) => SaveConfig();

    internal void OpenWeb()
    {
        if (Session.Server is { } server) Process.Start(new ProcessStartInfo(server) { UseShellExecute = true });
    }

    /// <summary>The agent's own browser profile, to sign in to sites by hand (Electron's "เปิดเบราว์เซอร์ของ Mimi").</summary>
    internal void OpenAgentBrowser()
    {
        if (current is null || Config.Server.Length == 0) return;
        var engine = AgentBrowser.Engine(Environment.GetEnvironmentVariable("MIMI_BROWSER_ENGINE"), File.Exists(Path.Combine(AppContext.BaseDirectory, "geckodriver.exe")), Environment.GetEnvironmentVariable, File.Exists);
        var browser = AgentBrowser.Find(engine, Environment.GetEnvironmentVariable, File.Exists);
        if (browser is null)
        {
            toasts.Show(Loc.T("app.could_not_open_mimis_browser"), Loc.T("app.edge_or_chrome_was_not_found"), null);
            return;
        }
        var profile = folders.AgentBrowserDir(Config.Server, current.Username);
        Directory.CreateDirectory(profile);
        var start = new ProcessStartInfo(browser) { UseShellExecute = false };
        foreach (var argument in AgentBrowser.Arguments(engine, profile)) start.ArgumentList.Add(argument);
        try
        {
            Process.Start(start);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            toasts.Show(Loc.T("app.could_not_open_mimis_browser"), error.Message, null);
        }
    }

    /// <summary>
    /// A chat file that is read or played is downloaded into the cache and opened with its Windows app; any other
    /// type is only saved where the person chooses (<see cref="DownloadedFiles"/>: one click never runs a file).
    /// </summary>
    internal async Task OpenFile(FileItem file)
    {
        try
        {
            var name = DownloadedFiles.SafeName(file.Name);
            if (!DownloadedFiles.CanOpen(name))
            {
                await SaveChatFile(file, name);
                return;
            }
            var bytes = await Session.Api.Bytes(file.Path);
            var dir = Path.Combine(folders.Cache, "files");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, name);
            await File.WriteAllBytesAsync(target, bytes);
            DownloadedFiles.MarkFromInternet(target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            chat.Error = Loc.T("app.could_not_open", ("name", file.Name), ("message", error.Message));
        }
    }

    internal void ShowChatError(string text) => chat.Error = text;

    /// <summary>"Save as" from the picture viewer or under a player.</summary>
    internal async Task SaveAs(FileItem file)
    {
        try
        {
            await SaveChatFile(file, DownloadedFiles.SafeName(file.Name));
        }
        catch (Exception error)
        {
            chat.Error = Loc.T("app.could_not_open", ("name", file.Name), ("message", error.Message));
        }
    }

    /// <summary>A chat file as a real file on this computer, for dragging out: marked as from the internet, like a saved one.</summary>
    internal async Task<Windows.Storage.StorageFile> FileToDrag(FileItem file)
    {
        var folder = Path.Combine(folders.Cache, "drag", Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, DownloadedFiles.SafeName(file.Name));
        await File.WriteAllBytesAsync(path, await Session.Api.Bytes(file.Path));
        DownloadedFiles.MarkFromInternet(path);
        return await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
    }

    private async Task SaveChatFile(FileItem file, string name)
    {
        var picker = new FileSavePicker { SuggestedFileName = name };
        var extension = Path.GetExtension(name);
        if (extension.Length == 0) extension = ".bin";
        picker.FileTypeChoices.Add(extension, [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.Handle);
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;
        await File.WriteAllBytesAsync(target.Path, await Session.Api.Bytes(file.Path));
        DownloadedFiles.MarkFromInternet(target.Path);
        chat.Info = Loc.T("app.saved_to_mimi_does_not_open", ("path", target.Path));
    }

    /// <summary>Downloads a server file (a CSV export, a backup) to where the person chooses.</summary>
    internal async Task Download(string path, string name)
    {
        try
        {
            var picker = new FileSavePicker { SuggestedFileName = name };
            var extension = Path.GetExtension(name);
            picker.FileTypeChoices.Add(extension.Length > 0 ? extension : Loc.T("common.file"), [extension.Length > 0 ? extension : ".bin"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, window.Handle);
            var target = await picker.PickSaveFileAsync();
            if (target is null) return;
            await File.WriteAllBytesAsync(target.Path, await Session.Api.Bytes(path));
        }
        catch (Exception error)
        {
            // Also used by pages that have no line for it (settings, backups): there it is said in a box.
            var problem = Loc.T("app.could_not_download", ("name", name), ("message", error.Message));
            if (window.CurrentPage == Page.Chat) chat.Error = problem;
            else Win32.Tell("Mimi", problem, error: true);
        }
    }

    // ---------- the PC agent ----------

    private PcAgentHost.Launch? PcLaunch()
    {
        if (current is null || Config.Server.Length == 0) return null;
        var usable = Config.PcAgent.Folders.Where(dir => AppConfig.FolderProblem(dir, home) is null).ToList();
        if (usable.Count == 0) return null;
        foreach (var dir in usable) Directory.CreateDirectory(dir);
        var (node, entry) = PcAgentFiles();
        if (entry is null) return null;
        var gecko = Path.Combine(AppContext.BaseDirectory, "geckodriver.exe");
        var env = PcAgentHost.AgentEnvironment(
            ServerAddress.WebSocketUrl(Config.Server).ToString(),
            usable,
            Config.PcAgent.Apps,
            Config.PcAgent.Shell,
            folders.AgentBrowserDir(Config.Server, current.Username),
            Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value, StringComparer.OrdinalIgnoreCase),
            File.Exists(gecko) ? gecko : null,
            AgentBrowser.Engine(Environment.GetEnvironmentVariable("MIMI_BROWSER_ENGINE"), File.Exists(gecko), Environment.GetEnvironmentVariable, File.Exists),
            Path.Combine(folders.Root, "pc-allowed.json"),
            Path.Combine(folders.Root, "undo"));
        return new PcAgentHost.Launch(node, entry, current.Token, env);
    }

    /// <summary>
    /// The packaged app carries node.exe and the PC agent's sources beside Mimi.exe (scripts/build-win-native.mjs);
    /// from the sources, the repository's packages/pc-agent runs with the node on PATH.
    /// </summary>
    private static (string Node, string? Entry) PcAgentFiles()
    {
        var baseDir = AppContext.BaseDirectory;
        var packaged = Path.Combine(baseDir, "pc-agent", "src", "main.ts");
        var bundledNode = Path.Combine(baseDir, "node", "node.exe");
        if (File.Exists(packaged)) return (File.Exists(bundledNode) ? bundledNode : "node", packaged);
        for (var dir = new DirectoryInfo(baseDir); dir is not null; dir = dir.Parent)
        {
            var source = Path.Combine(dir.FullName, "packages", "pc-agent", "src", "main.ts");
            if (File.Exists(source)) return ("node", source);
        }
        return ("node", null);
    }

    private void StartPcAgent()
    {
        if (current is null || !Config.PcAgent.Enabled) return;
        EnsureBrowserLendingHost();
        pc.Start();
        RefreshTray();
    }

    /// <summary>
    /// Registers app.mimi.browser for Chrome, Edge and Firefox once, on the first connect. The
    /// extension cannot talk to the PC agent until the browser can start its native messaging host.
    /// A failed attempt leaves no wrapper behind, so the next connect tries again.
    /// </summary>
    private async void EnsureBrowserLendingHost()
    {
        var wrapper = BrowserLending.WrapperPath(home);
        if (File.Exists(wrapper) || installingBrowserLendingHost) return;
        var (node, entry) = PcAgentFiles();
        var script = BrowserLending.InstallScript(entry);
        if (script is null || !File.Exists(script)) return;
        installingBrowserLendingHost = true;
        try
        {
            // Keep the inherited environment: install.ts resolves reg.exe through PATH.
            var start = new ProcessStartInfo(Programs.Resolve(node) ?? node, [script])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(script)!,
            };
            using var child = Process.Start(start)!;
            var output = await Task.WhenAll(child.StandardOutput.ReadToEndAsync(), child.StandardError.ReadToEndAsync());
            await child.WaitForExitAsync();
            if (child.ExitCode == 0) ui.Post(() => toasts.Show(Loc.T("app.browser_lending_host_installed"), "", null));
            else ui.Post(() => Win32.Tell(Loc.T("app.browser_lending_host_failed"), string.Join("\n", output).Trim(), error: true));
        }
        catch (Exception error)
        {
            ui.Post(() => Win32.Tell(Loc.T("app.browser_lending_host_failed"), error.Message, error: true));
        }
        finally
        {
            installingBrowserLendingHost = false;
        }
    }

    private bool installingBrowserLendingHost;

    /// <summary>The PC agent asks before it changes something on this computer (one box at a time: ConsentQueue).</summary>
    private ConsentAnswer AskConsent(ConsentRequest request)
    {
        // The one question that lets a coding job work unattended: it says what that allows and what it cannot limit.
        if (request.Job is { } job)
        {
            return Win32.Ask(Loc.T(ConsentTitle), Loc.T("app.job_consent",
                ("title", job.Title),
                ("folder", job.Folder),
                ("hours", Math.Round(job.Minutes / 60.0, 1).ToString(System.Globalization.CultureInfo.CurrentCulture))));
        }
        var who = request.Agent.Length > 0 ? $"\n{Loc.T("app.from_agent", ("agent", request.Agent))}" : "";
        // "No" is the default button (Win32.Ask): this box takes the focus while the person may be typing
        // somewhere else, and a stray Enter must not let anything happen on this computer.
        var text = $"{(request.Summary.Length > 0 ? request.Summary : Loc.T("app.mimi_wants_to_use_on_this", ("tool", request.Tool)))}\n\n{Loc.T("common.tool")}: {request.Tool} ({(request.Risk.Length > 0 ? request.Risk : "write")}){who}\n" +
            Loc.T("app.this_request_comes_from_mimi_on");
        if (request.Remember is not { } remember) return Win32.Ask(Loc.T(ConsentTitle), text);
        var command = remember.Kind == "command";
        var (yes, ticked) = Win32.AskWithTick(
            Loc.T(ConsentTitle),
            $"{text}\n\n{(command ? Loc.T("app.consent_remember_note_command") : Loc.T("app.consent_remember_note_file"))}",
            command ? Loc.T("app.consent_remember_command", ("folder", remember.Target)) : Loc.T("app.consent_remember_file", ("file", remember.Target)));
        return new ConsentAnswer(yes, ticked);
    }

    /// <summary>A command or path as one line of a menu ("&amp;" would be read as a shortcut key).</summary>
    private static string MenuLine(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (line.Length > 60 ? $"{line[..28]}…{line[^30..]}" : line).Replace("&", "&&");
    }

    internal async Task SetPcAgent(bool enabled)
    {
        if (enabled && !Config.PcAgent.Enabled)
        {
            var ok = Win32.Ask(Loc.T("app.let_mimi_use_this_computer"),
                Loc.T("app.agents_on_the_server_will_be", ("userName", Environment.UserName), ("list", string.Join("\n", Config.PcAgent.Folders))));
            if (!ok)
            {
                RefreshTray();
                return;
            }
        }
        Config.PcAgent.Enabled = enabled;
        SaveConfig();
        if (enabled) StartPcAgent();
        else await pc.Stop();
        RefreshTray();
    }

    internal async Task SetPcShell(bool enabled)
    {
        if (enabled && !Win32.Ask(Loc.T("app.let_mimi_run_commands_on_this"),
                Loc.T("app.shell_commands_closing_or_stopping", ("userName", Environment.UserName))))
        {
            RefreshTray();
            return;
        }
        Config.PcAgent.Shell = enabled;
        SaveConfig();
        await RestartPcAgent();
    }

    private async Task RestartPcAgent()
    {
        if (!pc.Running) return;
        await pc.Stop();
        StartPcAgent();
    }

    internal async Task AddFolder()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.Handle);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        if (AppConfig.FolderProblem(folder.Path, home) is { } problem)
        {
            Win32.Tell(Loc.T("app.cannot_use_this_folder"), $"{folder.Path}: {problem}");
            return;
        }
        if (!Config.PcAgent.Folders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) Config.PcAgent.Folders.Add(folder.Path);
        SaveConfig();
        await RestartPcAgent();
    }

    internal async Task RemoveFolder(string folder)
    {
        if (Config.PcAgent.Folders.Count <= 1)
        {
            Win32.Tell("Mimi", Loc.T("app.at_least_one_folder_is_required"));
            return;
        }
        Config.PcAgent.Folders.RemoveAll(dir => string.Equals(dir, folder, StringComparison.OrdinalIgnoreCase));
        SaveConfig();
        await RestartPcAgent();
    }

    // ---------- updates (Desktop/Updater.cs) ----------

    private async Task CheckForUpdate()
    {
        if (UpdateRepo is null || updating) return;
        try
        {
            PendingUpdate = await Updater.FindUpdate(http, UpdateRepo, Version);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return; // offline or GitHub unreachable: the next check tries again
        }
        RefreshTray();
        if (PendingUpdate is { } update) toasts.Show(Loc.T("app.mimi_is_ready_to_install", ("version", update.Version)), Loc.T("app.choose_update_on_the_mimi_icon"), null);
    }

    internal async Task InstallUpdate()
    {
        if (PendingUpdate is not { } update || updating) return;
        if (window.CurrentPage == Page.WorkflowEditor && workflowEditor.Unsaved)
        {
            // The update closes the app, and its own question can still be answered "no": nothing is discarded here.
            ShowWindow();
            Win32.Tell(Loc.T("app.update_mimi"), Loc.T("app.the_open_workflow_is_not_saved"));
            return;
        }
        if (!Win32.Ask(Loc.T("app.update_mimi"), Loc.T("app.update_mimi_to_version_current_download", ("version", update.Version), ("current", Version), ("size", Math.Round(update.Size / 1048576.0))), defaultNo: false)) return;
        updating = true;
        RefreshTray();
        try
        {
            var stage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mimi-update");
            var source = await Updater.Download(http, update, stage);
            var target = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            // A signed app only accepts an update signed by the same publisher.
            await Task.Run(() => Updater.CheckSignature(Environment.ProcessPath!, Path.Combine(source, "Mimi.exe")));
            Updater.StartSwap(source, target, stage);
            Quit();
        }
        catch (Exception error)
        {
            updating = false;
            RefreshTray();
            Win32.Tell(Loc.T("app.mimi_update_failed"), Loc.T("app.try_again_later_or_download_it", ("message", error.Message)), error: true);
        }
    }

    // ---------- the tray ----------

    private void RefreshTray()
    {
        chatListView?.PcAgent(Session.PcOnline, Config.PcAgent.Enabled ? pc.Status : Loc.T("app.not_connected"));
        if (tray is null) return;
        var unread = Session.Chats.Count(item => item.Unread);
        tray.Tip = current is null ? "Mimi" : $"Mimi{(current.Username.Length > 0 ? $" · {current.Username}" : "")}{(unread > 0 ? Loc.T("app.unread", ("unread", unread)) : "")}";
    }

    private IReadOnlyList<TrayItem> BuildMenu()
    {
        var signedIn = current is not null;
        var items = new List<TrayItem>();
        if (PendingUpdate is { } update)
        {
            items.Add(new TrayItem(updating ? Loc.T("app.updating_to", ("version", update.Version)) : Loc.T("app.update_to", ("version", update.Version)), () => ui.Post(() => _ = InstallUpdate()), Enabled: !updating));
            items.Add(TrayItem.Separator);
        }
        items.Add(new TrayItem(Loc.T("app.open_mimi"), () => ui.Post(ShowWindow)));
        if (signedIn)
        {
            items.Add(new TrayItem(Loc.T("common.settings"), () => ui.Post(() =>
            {
                ShowWindow();
                ShowSettings("system");
            })));
            items.Add(new TrayItem(Loc.T("common.open_mimis_browser"), () => ui.Post(OpenAgentBrowser)));
            items.Add(new TrayItem(Loc.T("app.tray_workspace"), () => ui.Post(ShowWorkspace)));
        }
        items.Add(new TrayItem(Loc.T("help.title"), () => ui.Post(() =>
        {
            ShowWindow();
            ShowHelp();
        })));
        items.Add(TrayItem.Separator);
        items.Add(new TrayItem(Loc.T("common.let_mimi_use_this_computer_pc"), () => ui.Post(() => _ = SetPcAgent(!Config.PcAgent.Enabled)), Checked: Config.PcAgent.Enabled));
        items.Add(new TrayItem(Loc.T("app.status", ("pcStatus", PcStatus)), Enabled: false));
        items.Add(new TrayItem(Loc.T("common.allow_running_commands_on_this_computer"), () => ui.Post(() => _ = SetPcShell(!Config.PcAgent.Shell)), Checked: Config.PcAgent.Shell, Enabled: Config.PcAgent.Enabled));
        // The stop button of unattended jobs: it goes straight to the PC agent, whatever the server says.
        foreach (var job in pc.Jobs)
        {
            items.Add(new TrayItem(Loc.T("app.tray_stop_job", ("title", job.Title)), () => ui.Post(() => pc.StopJob(job.JobId))));
        }
        if (pc.Remembered is { Count: > 0 } allowed)
        {
            items.Add(new TrayItem(Loc.T("app.tray_remembered", ("count", allowed.Count)), Children: [
                .. allowed.Select(entry => new TrayItem(Loc.T("app.tray_forget_one", ("target", MenuLine(entry.Target))), () => ui.Post(() => pc.Forget(entry.Id)))),
                TrayItem.Separator,
                new TrayItem(Loc.T("app.tray_forget_all"), () => ui.Post(() => pc.Forget(null))),
            ]));
        }
        items.Add(new TrayItem(Loc.T("common.automatic_sign_out"), Children: AppConfig.LockChoices.Select(minutes => new TrayItem(
            minutes == 0 ? Loc.T("common.off") : Loc.T("common.after_minutes_idle", ("minutes", minutes)),
            () => ui.Post(() =>
            {
                Config.AutoLockMinutes = minutes;
                SaveConfig();
            }),
            Checked: Config.AutoLockMinutes == minutes,
            Radio: true)).ToList()));
        items.Add(TrayItem.Separator);
        items.Add(new TrayItem(Loc.T("common.hide_when_clicking_elsewhere"), () => ui.Post(() =>
        {
            Config.Window.HideOnBlur = !Config.Window.HideOnBlur;
            SaveConfig();
        }), Checked: Config.Window.HideOnBlur));
        items.Add(new TrayItem(Loc.T("common.always_on_top"), () => ui.Post(() => SetOnTop(!Config.Window.OnTop)), Checked: Config.Window.OnTop));
        items.Add(TrayItem.Separator);
        if (Config.Server.Length > 0) items.Add(new TrayItem(Loc.T("common.change_server"), () => ui.Post(() => _ = SignOut("server", then: "connect"))));
        if (signedIn) items.Add(new TrayItem(Loc.T("common.sign_out"), () => ui.Post(() => _ = SignOut("logout"))));
        items.Add(new TrayItem(Loc.T("app.quit_mimi"), () => ui.Post(() => _ = QuitAsked())));
        return items;
    }

    /// <summary>"Not my device": nothing of the session outlives the app.</summary>
    private async Task QuitAsked()
    {
        if (HoldForUnsaved(() => _ = QuitAsked())) return;
        if (current is not null && !current.Remember)
        {
            await SignOut("quit", then: "quit");
            return;
        }
        Quit();
    }

    private void Quit()
    {
        if (quitting) return;
        quitting = true;
        lockTimer?.Stop();
        _ = pc.Stop();
        // Closing its stdin stops the core this app started (a Mimi that was already running stays).
        _ = localCore.Stop();
        speaker?.Dispose();
        Session.Dispose();
        tray?.Dispose();
        tray = null;
        toasts.Dispose();
        window.Quit();
        Exit();
    }
}
