using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// ตัวช่วยตั้งค่าของเส้นทาง "เปิดแอปแล้วได้งานภายใน 3 นาที" (งาน 1–4): สามขั้น — "เริ่มใช้งาน" (ผู้ให้บริการ,
/// การ์ดแผนรายเดือนก่อน API key ที่พับไว้) → "งานแรก" (เลือกงานจาก FirstJobs แล้วเตรียมผู้ช่วยจากแบบตั้งต้น
/// ของงานนั้น — มีอยู่แล้วใช้ตัวที่มี ไม่สร้างซ้ำ; โฟลเดอร์ที่อนุญาตกับ PC agent อยู่ใน "ขั้นสูง (ไม่บังคับ)")
/// → "ลองเลย" (ข้อความของงานถูกเติมในช่องพิมพ์ ผู้ใช้ตรวจแล้วกดส่งเอง — ไม่มี chat-send จากตัวช่วย)
/// เฟรมที่ใช้เป็นของเดิมทั้งหมด (settings-get / provider-connect / agent-presets + agent-save / settings-save)
/// และจบเหมือนเดิม: "mimi.setupDone" ของบัญชี กด "ข้าม / ปิด" ได้ทุกขั้น เปิดใหม่ได้ที่เมนู ☰ → ตัวช่วยตั้งค่า
/// </summary>
internal sealed partial class SetupWizard : UserControl
{
    private static string[] Steps => [Loc.T("setup.get_started"), Loc.T("setup.first_job"), Loc.T("setup.try_it")];

    /// <summary>คู่มือบน GitHub ที่ปุ่ม "ดูวิธี" ของทาง Claude เปิดให้ (docs/user-guide.md).</summary>
    private const string GuideUrl = "https://github.com/Nbcybg/Project-Mimi/blob/main/docs/user-guide.md";

    /// <summary>ประโยคไทยแทน error ดิบของทางผู้ให้บริการ (งาน 2): บอกสิ่งที่ตรวจเองได้ ไม่โชว์ JSON หรือคำของเซิร์ฟเวอร์.</summary>
    private static string ConnectHint => Loc.T("setup.could_not_connect_check_that_the");

    private readonly App app;
    private readonly MimiSession session;
    private readonly Lookups lookups;
    private readonly StackPanel chips = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly ContentControl body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button back;
    private readonly Button next;
    // Selectable: an error can carry a command to paste into a terminal.
    private readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private JsonElement settings;
    private List<JsonElement> presets = [];
    private List<JsonElement> agents = [];
    // Ollama / LM Studio ที่เซิร์ฟเวอร์ตรวจเจอ: เสนอให้ใช้ได้ในคลิกเดียว (เซิร์ฟเวอร์รุ่นเก่าไม่ตอบ = ไม่มีการ์ด)
    private List<JsonElement> localServers = [];
    private int step;
    private string jobKey = "reply";
    private string created = "";
    private string createdShown = "";
    // โฟลเดอร์ที่ผู้ใช้เลือกให้งานไฟล์ (เติมเป็นโฟลเดอร์โปรเจกต์ของ agent ที่สร้าง)
    private string jobFolder = "";
    // งานที่ผู้ช่วยซึ่งเพิ่งสร้าง (created) เตรียมไว้ให้
    private string createdJob = "";
    private string? authUrl;
    // รอผลการเชื่อมต่อผู้ให้บริการอยู่: error ของ provider-connect เป็น asynchronous (ไม่มี requestType
    // จากเซิร์ฟเวอร์) ใช้ธงนี้แปลงเป็นประโยคไทยแทนการโชว์ข้อความดิบ (งาน 2)
    private bool connecting;
    // พับ/กางของ Expander: Paint() วาดหน้าใหม่ทุกเฟรมที่เกี่ยวข้อง สถานะการพับต้องจำไว้เอง
    // ทางหลักตามแผน 2026-12-01: เปิดช่องใส่ API key ตั้งแต่เข้าขั้นผู้ให้บริการ
    private bool apiKeyOpen = true;
    private bool advancedOpen;
    private bool plansOpen;
    /// <summary>Prepares the assistant of the chosen job; null when there is one already. False when something is missing (it says what).</summary>
    private Func<bool>? prepare;

    public SetupWizard(App app, MimiSession session, Lookups lookups)
    {
        this.app = app;
        this.session = session;
        this.lookups = lookups;
        AutomationProperties.SetAutomationId(this, "SetupWizard");
        back = Ui.Button(Loc.T("common.back"), () => Go(step - 1), "ghost", "SetupBack");
        next = Ui.Button(Loc.T("common.next"), () => Next(), "pri", "SetupNext");
        var close = Ui.Button(Loc.T("setup.skip_close"), Finish, "ghost", "SetupClose", Loc.T("setup.close_the_assistant_reopen_from_setup"));
        var head = new StackPanel { Spacing = 8, Padding = new Thickness(16, 14, 16, 8) };
        head.Children.Add(Ui.Title(Loc.T("setup.set_up_mimi"), 18));
        head.Children.Add(new ScrollViewer { Content = chips, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled });
        var foot = new Grid { Padding = new Thickness(16, 8, 16, 12), ColumnSpacing = 6, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.Children.Add(close);
        Grid.SetColumn(back, 2);
        Grid.SetColumn(next, 3);
        foot.Children.Add(back);
        foot.Children.Add(next);
        // No background of its own: the window's weave shows behind the wizard.
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { Content = body, Padding = new Thickness(16, 4, 16, 16), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        var noteBox = new Border { Child = note, Padding = new Thickness(16, 0, 16, 4) };
        Grid.SetRow(noteBox, 2);
        Grid.SetRow(foot, 3);
        root.Children.Add(head);
        root.Children.Add(scroll);
        root.Children.Add(noteBox);
        root.Children.Add(foot);
        Content = root;
        session.Raw += OnRaw;
    }

    /// <summary>ปิดแล้ว (ทำเสร็จหรือข้าม): หน้าแชตเปิดต่อ</summary>
    public event Action? Closed;

    public void Open(int at = 0, string? job = null)
    {
        step = at;
        if (job is not null) jobKey = job;
        created = "";
        createdShown = "";
        jobFolder = "";
        session.Send(ClientFrames.Simple("settings-get"));
        session.Send(ClientFrames.Simple("agent-presets"));
        session.Send(ClientFrames.Simple("agents-list"));
        session.Send(ClientFrames.Simple("runtimes-list"));
        Paint();
    }

    private void OnRaw(string type, JsonElement json)
    {
        switch (type)
        {
            case "settings":
                settings = json.At("settings").Clone();
                connecting = false; // a settings broadcast means the connection took
                break;
            case "runtimes":
                var found = json.A("local").Select(server => server.Clone()).ToList();
                // วาดใหม่เฉพาะเมื่อเปลี่ยนจริง: ไม่ลบสิ่งที่กำลังพิมพ์อยู่ในช่อง API key
                if (found.Select(server => server.GetRawText()).SequenceEqual(localServers.Select(server => server.GetRawText()))) return;
                localServers = found;
                break;
            case "agent-presets":
                presets = json.A("presets").Select(preset => preset.Clone()).ToList();
                break;
            case "agents":
                agents = json.A("agents").Where(agent => agent.S("name") != "overseer").Select(agent => agent.Clone()).ToList();
                break;
            case "provider-auth-url":
                authUrl = json.S("url");
                if (authUrl.Length == 0) break;
                if (Mimi.Core.Desktop.WebLinks.Safe(authUrl) is not { } signIn)
                {
                    Note(Loc.T("setup.refused_sign_in_link"), "Bad");
                    return;
                }
                Process.Start(new ProcessStartInfo(signIn) { UseShellExecute = true });
                break;
            case "error" when Visibility == Visibility.Visible:
                // The core's provider-connect failure is asynchronous and carries no requestType: the flag says whose error this is.
                if (connecting)
                {
                    connecting = false;
                    Note(ConnectHint, "Bad");
                    return;
                }
                Note(ErrorText(json), "Bad");
                return;
            default:
                return;
        }
        if (Visibility == Visibility.Visible) Paint();
    }

    private IEnumerable<JsonElement> Connected => settings.A("providers").Where(provider => provider.B("connected"));

    // ขั้น 0 ต้องพร้อมจริง; ขั้น "งานแรก" กับ "ลองเลย" ไปต่อได้เสมอ (งาน 1: เลือกงานไม่บังคับ เตรียมผู้ช่วยไม่สำเร็จก็ลองต่อได้)
    private bool Ready(int index) => index switch
    {
        0 => Connected.Any() && settings.S("defaults.model").Length > 0,
        _ => true,
    };

    /// <summary>คำของเซิร์ฟเวอร์เป็นของคนเขียนโปรแกรม — ผู้ใช้ได้ประโยคที่บอกว่าจะตรวจอะไร (งาน 2); ทาง provider ไม่โชว์ข้อความดิบเลย.</summary>
    private string ErrorText(JsonElement json)
    {
        switch (json.S("requestType"))
        {
            case "provider-connect" or "chatgpt-plan-connect" or "provider-update":
                return ConnectHint;
            case "agent-save":
                // งาน 1: สร้างไม่สำเร็จก็ไปขั้นถัดไปได้อยู่ — บอกสาเหตุแล้วปล่อยให้เดินต่อ
                created = "";
                var why = json.S("message");
                return Loc.T("setup.could_not_create_the_assistant_you", ("reason", (why.Length > 0 ? $" ({why})" : "")));
            default:
                return json.S("message");
        }
    }

    private void Note(string text, string brush = "Muted")
    {
        note.Text = text;
        note.Foreground = Theme.Brush(brush);
    }

    /// <summary>"Next" does what the page says: on the job page it prepares the assistant first.</summary>
    private void Next()
    {
        if (step == 1 && created.Length == 0 && prepare is not null && !prepare()) return;
        Go(step + 1);
    }

    private void Go(int to)
    {
        if (to < 0 || to >= Steps.Length) return;
        if (to > step && !Ready(step))
        {
            Note(Loc.T("setup.connect_a_provider_and_choose_the"), "Warn");
            return;
        }
        step = to;
        Note("");
        Paint();
    }

    private void Finish()
    {
        session.SetUi("mimi.setupDone", "1");
        Closed?.Invoke();
    }

    private void Paint()
    {
        chips.Children.Clear();
        for (var i = 0; i < Steps.Length; i++)
        {
            var index = i;
            var done = i == 0 ? Ready(0) : i < step;
            var chip = new Button
            {
                Content = $"{(done ? "✓ " : "")}{i + 1}. {Steps[i]}",
                FontSize = 12,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10, 3, 10, 3),
                Background = Theme.Brush(i == step ? "AccentSoft" : "Panel"),
                BorderBrush = Theme.Brush(i == step ? "Accent" : "Line"),
                Foreground = Theme.Brush(i == step ? "AccentText" : done ? "Ok" : "Ink2"),
            };
            AutomationProperties.SetAutomationId(chip, $"setup-step-{i}");
            chip.Click += (_, _) => Go(index);
            chips.Children.Add(chip);
        }
        back.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        next.Visibility = step == Steps.Length - 1 ? Visibility.Collapsed : Visibility.Visible;
        var panel = new StackPanel { Spacing = 12 };
        switch (step)
        {
            case 0:
                ProviderStep(panel);
                break;
            case 1:
                JobStep(panel);
                break;
            default:
                TestStep(panel);
                break;
        }
        body.Content = panel;
    }

    /// <summary>การ์ดตัวเลือกใหญ่ (งาน 2: แผนรายเดือน · งาน 1: งานแรก): หัวข้อ คำอธิบาย และสิ่งที่กดได้ในการ์ดเดียว.</summary>
    private Button ChoiceCard(string title, string description, params UIElement[] below)
    {
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(Ui.Hint(description));
        foreach (var item in below) text.Children.Add(item);
        return new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(18),
            Background = Theme.Brush("Panel"),
            BorderBrush = Theme.Brush("Line"),
        };
    }

    // ---------- ขั้น 0: เริ่มใช้งาน (งาน 2) ----------

    private void ProviderStep(StackPanel panel)
    {
        panel.Children.Add(Ui.Hint(Loc.T("setup.choose_how_mimi_talks_to_a")));
        var connected = Connected.ToList();
        if (connected.Count > 0)
        {
            panel.Children.Add(Ui.Pill(Loc.T("setup.connected", ("list", string.Join(", ", connected.Select(provider => provider.S("name") is { Length: > 0 } name ? name : provider.S("id"))))), "Ok"));
            var chosen = settings.S("defaults.model");
            var model = ModelList.Field(new ModelListOptions
            {
                Lookups = () => lookups,
                Current = () => chosen,
                Pick = value =>
                {
                    chosen = value;
                    session.Send(ClientFrames.Json("settings-save", new JsonObject { ["defaults"] = new JsonObject { ["model"] = value } }));
                },
                Prefix = "Setup",
                Presets = false,
                Capability = "model",
            }, Loc.T("setup.main_model_used_when_nothing_else"), "SetupModel", Loc.T("setup.choose_the_main_model_for_chat"));
            panel.Children.Add(Ui.Field(Loc.T("setup.main_model_used_when_nothing_else"), model, settings.S("defaults.model").Length == 0 ? Loc.T("setup.choose_a_main_model_before_the") : null));
        }
        else
        {
            // ขั้น 0 บอกชัดว่ายังขาดอะไร แทนการรอให้กด "ถัดไป" แล้วเจอคำเตือน (งาน ease of use ของ step 0)
            panel.Children.Add(Ui.Pill(settings.ValueKind == JsonValueKind.Object ? Loc.T("setup.no_model_provider_connected_yet_choose") : Loc.T("setup.loading_settings"), "Todo"));
        }
        // แผน 2026-12-01: API key เป็นทางหลัก (เงื่อนไขชัดเจนและใช้กับทุกผู้ให้บริการ)
        panel.Children.Add(Ui.Hint(Loc.T("setup.api_key_recommended")));
        var provider = new ComboBox { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = Loc.T("setup.e_g_anthropic_openai_deepseek") };
        AutomationProperties.SetName(provider, Loc.T("setup.provider"));
        AutomationProperties.SetAutomationId(provider, "SetupProviderBox");
        foreach (var (value, label) in lookups.Get("catalog")) provider.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        var key = new PasswordBox { PlaceholderText = "API key" };
        AutomationProperties.SetName(key, "API key");
        AutomationProperties.SetAutomationId(key, "SetupApiKeyBox");
        var keyForm = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        // Somebody who has never seen a key: what it is, one place to get one, and what it costs.
        keyForm.Children.Add(Ui.Hint(Loc.T("setup.what_a_key_is")));
        var getKey = new HyperlinkButton { Padding = new Thickness(0, 2, 0, 2), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(getKey, "SetupKeyPage");
        void ShowKeyPage()
        {
            var id = (provider.SelectedItem as ComboBoxItem)?.Tag as string ?? provider.Text;
            var page = ProviderKeyPages.Of(id);
            getKey.Visibility = page is null ? Visibility.Collapsed : Visibility.Visible;
            if (page is null) return;
            getKey.NavigateUri = page;
            getKey.Content = Loc.T("setup.get_a_key_at", ("host", page.Host));
        }
        provider.SelectionChanged += (_, _) => ShowKeyPage();
        provider.TextSubmitted += (_, _) => ShowKeyPage();
        if (connected.Count == 0)
        {
            keyForm.Children.Add(ChoiceCard(Loc.T("setup.first_key_title"), Loc.T("setup.first_key_text"),
                Ui.Button(Loc.T("setup.first_key_open"), () =>
                {
                    provider.SelectedItem = provider.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == ProviderKeyPages.First);
                    if (provider.SelectedItem is null) provider.Text = ProviderKeyPages.First;
                    ShowKeyPage();
                    if (ProviderKeyPages.Of(ProviderKeyPages.First) is { } page) Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
                    Note(Loc.T("setup.paste_the_key"), "Muted");
                    key.Focus(FocusState.Programmatic);
                }, "pri", "SetupFirstKey")));
        }
        keyForm.Children.Add(Ui.Field(Loc.T("setup.provider"), provider, Loc.T("setup.anthropic_openai_deepseek_google_or_any")));
        keyForm.Children.Add(getKey);
        keyForm.Children.Add(Ui.Field("API key", key));
        keyForm.Children.Add(Ui.Button(Loc.T("setup.connect_and_fetch_models"), () =>
        {
            var id = (provider.SelectedItem as ComboBoxItem)?.Tag as string ?? provider.Text.Trim().ToLowerInvariant();
            if (id.Length == 0)
            {
                Note(Loc.T("setup.choose_or_type_a_provider_name"), "Warn");
                return;
            }
            connecting = true;
            session.Send(ClientFrames.Json("provider-connect", new JsonObject { ["id"] = id, ["apiKey"] = key.Password.Length > 0 ? key.Password : null }));
            key.Password = "";
            Note(Loc.T("setup.connecting_and_fetching_its_model_list", ("id", id)), "Muted");
            Later();
        }, "pri", "SetupConnect"));
        var fold = new Expander { Header = Loc.T("setup.use_another_provider_api_key"), IsExpanded = apiKeyOpen, Content = keyForm, HorizontalAlignment = HorizontalAlignment.Stretch };
        fold.Expanding += (_, _) => apiKeyOpen = true;
        fold.Collapsed += (_, _) => apiKeyOpen = false;
        AutomationProperties.SetAutomationId(fold, "SetupApiKey");
        Motion.Accordion(fold);
        panel.Children.Add(fold);

        // โมเดลที่รันอยู่ในเครื่องแล้ว: ไม่ต้องมีคีย์และไม่มีเรื่องเงื่อนไขของบริการภายนอก
        foreach (var server in localServers.Where(server => server.B("running") && !server.B("connected") && server.A("models").Any()))
        {
            var id = server.S("id");
            var name = server.S("name");
            panel.Children.Add(ChoiceCard(Loc.T("setup.found_on_this_computer", ("name", name)), Loc.T("setup.model_s_usable_without_an_api", ("count", server.A("models").Count())),
                Ui.Button(Loc.T("common.using", ("name", name)), () =>
                {
                    session.Send(ClientFrames.Json("local-connect", new JsonObject { ["id"] = id }));
                    Note(Loc.T("setup.connecting", ("name", name)), "Muted");
                    Later();
                }, "pri", $"SetupLocal_{id}")));
        }

        // แพ็กเกจรายเดือน: ใช้โควตาของผู้ใช้เอง มีความเสี่ยงด้านเงื่อนไขจึงพับไว้หลังทางหลัก
        var plans = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        plans.Children.Add(Ui.Hint(Loc.T("manage.monthly_plan_risk"), "Warn"));
        plans.Children.Add(ChoiceCard(Loc.T("setup.use_your_chatgpt_subscription"), Loc.T("setup.opens_openais_sign_in_page_in"),
            Ui.Button(Loc.T("setup.connect_chatgpt"), () =>
            {
                connecting = true;
                session.Send(ClientFrames.Simple("chatgpt-plan-connect"));
                Note(Loc.T("setup.opening_the_sign_in_page_in"), "Muted");
                // ทาง Claude ถาม settings ซ้ำรอบหนึ่งแล้ว ทางนี้ก็ต้องถามด้วย เผื่อ broadcast ตอนเชื่อมต่อสำเร็จมาไม่ถึง
                Later();
            }, "", "SetupChatgptPlan")));
        // The disclosure stands on the card: pressing the button is the yes to the download.
        plans.Children.Add(ChoiceCard(Loc.T("setup.use_your_claude_subscription"),
            Loc.T("setup.uses_anthropics_component_not_open"),
            Ui.Row(6,
                Ui.Button(Loc.T("common.install_and_connect_claude"), () =>
                {
                    // Not the "connecting" flag: a failure here must show the server's own words (the sign-in command).
                    connecting = false;
                    session.Send(Catalog.InstallClaude());
                    Note(Loc.T("setup.installing_and_connecting_the_first"), "Muted");
                    Later();
                }, "", "SetupClaudePlan"),
                new HyperlinkButton { Content = Loc.T("setup.how_to"), FontSize = 12, Padding = new Thickness(4, 0, 0, 0), NavigateUri = new Uri(GuideUrl) })));
        var planFold = new Expander { Header = Loc.T("setup.monthly_plans"), IsExpanded = plansOpen, Content = plans, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        planFold.Expanding += (_, _) => plansOpen = true;
        planFold.Collapsed += (_, _) => plansOpen = false;
        AutomationProperties.SetAutomationId(planFold, "SetupPlans");
        Motion.Accordion(planFold);
        panel.Children.Add(planFold);
    }

    /// <summary>การเชื่อมต่อใช้เวลาแป๊บ: ถาม settings ใหม่อีกรอบ</summary>
    private async void Later()
    {
        await Task.Delay(2500);
        session.Send(ClientFrames.Simple("settings-get"));
    }

    // ---------- ขั้น 1: งานแรก (งาน 1 + งาน 3 + งาน 4) ----------

    private void JobStep(StackPanel panel)
    {
        prepare = null;
        if (created.Length > 0) panel.Children.Add(Ui.Pill(Loc.T("setup.created", ("createdShown", createdShown)), "Ok"));
        else if (WaitsForFolder(jobKey)) panel.Children.Add(Ui.Pill(Loc.T("setup.the_chosen_job_needs_an_assistant"), "Todo"));
        else if (agents.Count > 0) panel.Children.Add(Ui.Pill(Loc.T("setup.you_already_have_assistants_you_can", ("list", string.Join(", ", agents.Select(agent => agent.S("displayName") is { Length: > 0 } shown ? shown : agent.S("name"))))), "Ok"));
        panel.Children.Add(Ui.Hint(Loc.T("setup.pick_the_first_job_you_want")));
        var taken = agents.Select(agent => agent.S("name")).Append("overseer").ToHashSet();
        foreach (var entry in FirstJobs.All)
        {
            var card = ChoiceCard(entry.Title, entry.Description, Ui.Hint(Loc.T("setup.needs", ("needs", entry.Needs)), "Faint"));
            var on = entry.Key == jobKey;
            card.Background = Theme.Brush(on ? "AccentSoft" : "Panel");
            card.BorderBrush = Theme.Brush(on ? "Accent" : "Line");
            AutomationProperties.SetAutomationId(card, $"SetupJob{FirstJobs.Pascal(entry.Key)}");
            card.Click += (_, _) =>
            {
                jobKey = entry.Key;
                Paint();
            };
            panel.Children.Add(card);
        }
        var job = FirstJobs.Of(jobKey) ?? FirstJobs.All[0];
        // มีผู้ช่วยอยู่แล้ว = ใช้ตัวที่มี ไม่สร้างซ้ำ (งาน 1); ยังไม่มี = เตรียมจากแบบตั้งต้นของงานที่เลือก
        // งานที่ต้องมีโฟลเดอร์นับเฉพาะผู้ช่วยที่ทำงานนั้นได้ ไม่ใช่ผู้ช่วยตัวไหนก็ได้
        var prepared = PresetOfJob(job.Key) is { } wanted && PresetAgents.Needs(wanted).Length > 0
            ? PresetAgents.ForFolderWork(wanted, agents) is not null || (created.Length > 0 && createdJob == job.Key)
            : agents.Count > 0 || created.Length > 0;
        if (prepared || presets.Count == 0)
        {
            if (presets.Count == 0 && agents.Count == 0 && created.Length == 0) panel.Children.Add(Ui.Hint(Loc.T("setup.loading_starter_assistants"), "Faint"));
            panel.Children.Add(SearchLink());
            panel.Children.Add(Advanced());
            return;
        }
        var chosen = presets.FirstOrDefault(preset => preset.S("id") == job.PresetId);
        if (chosen.ValueKind != JsonValueKind.Object) chosen = presets[0];
        var shown = new TextBox { Text = chosen.S("displayName") };
        AutomationProperties.SetAutomationId(shown, "SetupDisplayName");
        var slugLine = Ui.Hint("");
        void RefreshSlug() => slugLine.Text = Loc.T("common.internal_name", ("name", AgentSlug.Unique(AgentSlug.Slug(shown.Text.Trim(), chosen.S("name")), taken)));
        shown.TextChanged += (_, _) => RefreshSlug();
        RefreshSlug();
        panel.Children.Add(Ui.Field(Loc.T("common.display_name"), shown, Loc.T("setup.any_language_works_including_thai_the")));
        panel.Children.Add(slugLine);
        var needs = PresetAgents.Needs(chosen);
        if (needs.Length > 0)
        {
            panel.Children.Add(Ui.Pill(jobFolder.Length > 0 ? Loc.T("setup.working_folder", ("jobFolder", jobFolder)) : Loc.T("setup.no_working_folder_chosen_yet"), jobFolder.Length > 0 ? "Ok" : "Todo"));
            panel.Children.Add(Ui.Button(needs == "repo" ? Loc.T("setup.choose_a_git_repo") : Loc.T("setup.choose_the_folder_to_organize"), PickJobFolder, "", "SetupJobFolder"));
            panel.Children.Add(Ui.Hint(Loc.T("setup.this_assistant_starts_in_the_chosen")));
        }
        prepare = () =>
        {
            if (needs.Length > 0)
            {
                if (jobFolder.Length == 0)
                {
                    Note(Loc.T("setup.choose_the_folder_to_organize_first"), "Warn");
                    return false;
                }
                var allowed = settings.Strings("allowedDirs").ToList();
                var (problem, dirs) = WorkspaceText.FolderForAgent(jobFolder, allowed);
                if (problem is not null)
                {
                    Note(problem, "Warn");
                    return false;
                }
                // ส่งก่อน agent-save: เซิร์ฟเวอร์ตรวจว่าโฟลเดอร์ของ agent อยู่ในรายการที่อนุญาตแล้ว
                if (dirs.Count != allowed.Count) SaveDirs(dirs);
            }
            createdShown = shown.Text.Trim() is { Length: > 0 } typed ? typed : chosen.S("displayName");
            created = AgentSlug.Unique(AgentSlug.Slug(createdShown, chosen.S("name")), taken);
            createdJob = job.Key;
            session.Send(ClientFrames.Json("agent-save", new JsonObject
            {
                ["agent"] = PresetAgents.View(chosen, created, createdShown, workingFolder: needs.Length > 0 ? jobFolder : ""),
            }));
            Note(Loc.T("setup.creating_you_can_go_to_the", ("createdShown", createdShown)), "Muted");
            return true;
        };
        panel.Children.Add(Ui.Button(Loc.T("setup.prepare_an_assistant_for", ("title", job.Title)), () => prepare?.Invoke(), "", "SetupCreateAgent"));
        panel.Children.Add(SearchLink());
        panel.Children.Add(Advanced());
    }

    /// <summary>Without a service of its own web search has only DuckDuckGo, which often refuses. Optional, so only a card that opens the page.</summary>
    private Button SearchLink()
    {
        var card = ChoiceCard(Loc.T("search.setup_title"), Loc.T("search.setup_text"));
        AutomationProperties.SetAutomationId(card, "SetupSearch");
        card.Click += (_, _) => app.ShowHub("search");
        return card;
    }

    private JsonElement? PresetOfJob(string key)
    {
        var job = FirstJobs.Of(key) ?? FirstJobs.All[0];
        var found = presets.FirstOrDefault(preset => preset.S("id") == job.PresetId);
        return found.ValueKind == JsonValueKind.Object ? found : null;
    }

    /// <summary>งานนี้ต้องมีโฟลเดอร์ และยังไม่มีผู้ช่วยตัวไหนทำได้</summary>
    private bool WaitsForFolder(string key) =>
        PresetOfJob(key) is { } preset && PresetAgents.Needs(preset).Length > 0 && PresetAgents.ForFolderWork(preset, agents) is null;

    /// <summary>
    /// ขั้นสูงของขั้น "งานแรก" (งาน 3): โฟลเดอร์ที่อนุญาตเป็นชิป (เพิ่มด้วยตัวเลือกโฟลเดอร์ของ Windows ไม่ต้องพิมพ์ path)
    /// และ PC agent ของเครื่องนี้ — พับไว้โดยปกติ ไม่บังคับใคร
    /// </summary>
    private Expander Advanced()
    {
        var body = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        var online = session.PcOnline;
        body.Children.Add(Ui.Pill(online ? Loc.T("setup.pc_agent_connected") : Loc.T("setup.pc_agent_not_connected_yet", ("pcStatus", app.PcStatus)), online ? "Ok" : "Warn"));
        body.Children.Add(Ui.Section(Loc.T("setup.allowed_folders")));
        body.Children.Add(Ui.Hint(Loc.T("setup.folders_assistants_can_read_and_edit")));
        var chips = new StackPanel { Spacing = 4 };
        var dirs = settings.Strings("allowedDirs").ToList();
        if (dirs.Count == 0) chips.Children.Add(Ui.Hint(Loc.T("setup.none_yet_press_add_folder_only"), "Faint"));
        for (var i = 0; i < dirs.Count; i++)
        {
            var dir = dirs[i];
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = dir, FontSize = 12, Foreground = Theme.Brush("Ink2"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true });
            var remove = Ui.IconButton(Ui.GlyphCancel, () => SaveDirs(dirs.Where(entry => !string.Equals(entry, dir, StringComparison.OrdinalIgnoreCase))), Loc.T("setup.remove_this_folder"), Loc.T("setup.remove_this_folder"), id: $"SetupRemoveFolder-{i}", size: 32);
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            chips.Children.Add(new Border
            {
                Background = Theme.Brush("Panel"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(9, 2, 2, 2),
                Child = row,
            });
        }
        chips.Children.Add(Ui.Button(Loc.T("setup.add_folder"), PickFolder, "", "SetupAddFolder"));
        body.Children.Add(chips);
        var toggle = new ToggleSwitch { Header = Loc.T("common.let_mimi_use_this_computer_pc"), IsOn = app.Config.PcAgent.Enabled, OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off") };
        toggle.Toggled += async (_, _) =>
        {
            await app.SetPcAgent(toggle.IsOn);
            await Task.Delay(1500);
            Paint();
        };
        body.Children.Add(toggle);
        body.Children.Add(Ui.Hint(Loc.T("setup.give_only_the_folders_you_want"), "Faint"));
        var expander = new Expander { Header = Loc.T("setup.advanced_optional"), IsExpanded = advancedOpen, Content = body, HorizontalAlignment = HorizontalAlignment.Stretch };
        expander.Expanding += (_, _) => advancedOpen = true;
        expander.Collapsed += (_, _) => advancedOpen = false;
        AutomationProperties.SetAutomationId(expander, "SetupAdvanced");
        Motion.Accordion(expander);
        return expander;
    }

    /// <summary>เลือกโฟลเดอร์ด้วยตัวเลือกโฟลเดอร์ของ Windows (งาน 3) — ยกเลิกแล้วค่าเดิมอยู่ครบ ไม่มีอะไรเปลี่ยน.</summary>
    private async void PickFolder()
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, app.WindowHandle);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            var dirs = settings.Strings("allowedDirs").ToList();
            if (!dirs.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) dirs.Add(folder.Path);
            SaveDirs(dirs);
            Note(Loc.T("setup.folders_saved"), "Ok");
        }
        catch (Exception error)
        {
            Note(Loc.T("setup.could_not_open_the_folder_picker", ("message", error.Message)), "Bad");
        }
    }

    private async void PickJobFolder()
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, app.WindowHandle);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            jobFolder = folder.Path;
            Paint();
        }
        catch (Exception error)
        {
            Note(Loc.T("setup.could_not_open_the_folder_picker", ("message", error.Message)), "Bad");
        }
    }

    /// <summary>เก็บรายการโฟลเดอร์ที่อนุญาตด้วย settings-save รูปแบบเดิม (array ของ path) — เซิร์ฟเวอร์ตอบ settings กลับมา แล้วชิปวาดใหม่เอง.</summary>
    private void SaveDirs(IEnumerable<string> dirs)
    {
        session.Send(ClientFrames.Json("settings-save", new JsonObject { ["allowedDirs"] = new JsonArray(dirs.Select(dir => (JsonNode)dir).ToArray()) }));
    }

    // ---------- ขั้น 2: ลองเลย (งาน 1) ----------

    private void TestStep(StackPanel panel)
    {
        if (!Ready(0))
        {
            panel.Children.Add(Ui.Pill(Loc.T("setup.not_ready_yet_connect_a_provider"), "Warn"));
            panel.Children.Add(Ui.Button(Loc.T("setup.back_to_get_started"), () => Go(0), "", "SetupBackToProvider"));
            panel.Children.Add(Ui.Hint(Loc.T("setup.connect_and_choose_the_main_model")));
            return;
        }
        var job = FirstJobs.Of(jobKey) ?? FirstJobs.All[0];
        if (agents.Count == 0 || (WaitsForFolder(job.Key) && !(created.Length > 0 && createdJob == job.Key)))
        {
            if (created.Length > 0 && agents.All(agent => agent.S("name") != created))
            {
                // "Next" just asked for it: the page fills in when the core answers.
                panel.Children.Add(Ui.Hint(Loc.T("setup.creating_wait", ("createdShown", createdShown))));
                return;
            }
            panel.Children.Add(Ui.Hint(Loc.T("setup.no_assistant_to_talk_to_yet"), "Warn"));
            panel.Children.Add(Ui.Button(Loc.T("setup.back_to_first_job"), () => Go(1), "", "SetupBackToJobs"));
            panel.Children.Add(Ui.Hint(Loc.T("setup.chosen_job", ("title", job.Title), ("description", job.Description)), "Faint"));
            return;
        }
        var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var agent in agents) pick.Items.Add(new ComboBoxItem { Content = agent.S("displayName") is { Length: > 0 } shown ? shown : agent.S("name"), Tag = agent.S("name") });
        var suited = createdJob == job.Key && created.Length > 0 ? created
            : PresetOfJob(job.Key) is { } wanted && PresetAgents.Needs(wanted).Length > 0 ? PresetAgents.ForFolderWork(wanted, agents)
            : created;
        pick.SelectedItem = pick.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == suited) ?? pick.Items[0];
        var text = new TextBox { Text = job.DraftText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
        AutomationProperties.SetName(text, Loc.T("setup.text_that_will_be_in_the"));
        if (app.Config.PcAgent.Enabled) panel.Children.Add(Ui.Hint(Loc.T("setup.files_are_open_to_mimi", ("folders", string.Join(", ", app.Config.PcAgent.Folders)))));
        panel.Children.Add(Ui.Hint(Loc.T("setup.the_text_goes_into_the_message")));
        panel.Children.Add(Ui.Field(Loc.T("setup.talk_to"), pick));
        panel.Children.Add(Ui.Field(Loc.T("setup.the_jobs_opening_message"), text));
        panel.Children.Add(Ui.Button(Loc.T("setup.open_a_chat_with_this_message"), () =>
        {
            session.SetUi("mimi.setupDone", "1");
            app.StartJobChat((string)((ComboBoxItem)pick.SelectedItem!).Tag, text.Text.Trim() is { Length: > 0 } typed ? typed : job.DraftText);
        }, "pri", "SetupTest"));
    }
}
