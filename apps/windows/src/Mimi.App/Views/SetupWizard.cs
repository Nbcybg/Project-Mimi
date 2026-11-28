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
    private static readonly string[] Steps = ["เริ่มใช้งาน", "งานแรก", "ลองเลย"];

    /// <summary>คู่มือบน GitHub ที่ปุ่ม "ดูวิธี" ของทาง Claude เปิดให้ (docs/user-guide.md).</summary>
    private const string GuideUrl = "https://github.com/Nbcybg/Project-Mimi/blob/main/docs/user-guide.md";

    /// <summary>ประโยคไทยแทน error ดิบของทางผู้ให้บริการ (งาน 2): บอกสิ่งที่ตรวจเองได้ ไม่โชว์ JSON หรือคำของเซิร์ฟเวอร์.</summary>
    private const string ConnectHint = "เชื่อมต่อไม่ได้ — ตรวจว่า API key ถูกต้องและเครื่องนี้ออกอินเทอร์เน็ตได้";

    private readonly App app;
    private readonly MimiSession session;
    private readonly Lookups lookups;
    private readonly StackPanel chips = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly ContentControl body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button back;
    private readonly Button next;
    private readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private JsonElement settings;
    private List<JsonElement> presets = [];
    private List<JsonElement> agents = [];
    private int step;
    private string jobKey = "reply";
    private string created = "";
    private string createdShown = "";
    private string? authUrl;
    // รอผลการเชื่อมต่อผู้ให้บริการอยู่: error ของ provider-connect เป็น asynchronous (ไม่มี requestType
    // จากเซิร์ฟเวอร์) ใช้ธงนี้แปลงเป็นประโยคไทยแทนการโชว์ข้อความดิบ (งาน 2)
    private bool connecting;
    // พับ/กางของ Expander: Paint() วาดหน้าใหม่ทุกเฟรมที่เกี่ยวข้อง สถานะการพับต้องจำไว้เอง
    private bool apiKeyOpen;
    private bool advancedOpen;

    public SetupWizard(App app, MimiSession session, Lookups lookups)
    {
        this.app = app;
        this.session = session;
        this.lookups = lookups;
        AutomationProperties.SetAutomationId(this, "SetupWizard");
        back = Ui.Button("ย้อนกลับ", () => Go(step - 1), "ghost", "SetupBack");
        next = Ui.Button("ถัดไป", () => Go(step + 1), "pri", "SetupNext");
        var close = Ui.Button("ข้าม / ปิด", Finish, "ghost", "SetupClose", "ปิดตัวช่วย (เปิดใหม่ได้ที่เมนู ☰ → ตัวช่วยตั้งค่า)");
        var head = new StackPanel { Spacing = 8, Padding = new Thickness(16, 14, 16, 8) };
        head.Children.Add(Ui.Title("ตั้งค่าเริ่มต้น Mimi", 18));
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
        var root = new Grid { Background = Theme.Brush("Bg") };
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

    public void Open(int at = 0)
    {
        step = at;
        created = "";
        createdShown = "";
        session.Send(ClientFrames.Simple("settings-get"));
        session.Send(ClientFrames.Simple("agent-presets"));
        session.Send(ClientFrames.Simple("agents-list"));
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
            case "agent-presets":
                presets = json.A("presets").Select(preset => preset.Clone()).ToList();
                break;
            case "agents":
                agents = json.A("agents").Where(agent => agent.S("name") != "overseer").Select(agent => agent.Clone()).ToList();
                break;
            case "provider-auth-url":
                authUrl = json.S("url");
                if (authUrl.Length > 0) Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });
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
                return $"สร้างผู้ช่วยไม่สำเร็จ{(why.Length > 0 ? $" ({why})" : "")} — ยังไปขั้นถัดไปได้ แล้วลองใหม่ได้ที่หน้า \"ผู้ช่วย\"";
            default:
                return json.S("message");
        }
    }

    private void Note(string text, string brush = "Muted")
    {
        note.Text = text;
        note.Foreground = Theme.Brush(brush);
    }

    private void Go(int to)
    {
        if (to < 0 || to >= Steps.Length) return;
        if (to > step && !Ready(step))
        {
            Note("เชื่อมต่อผู้ให้บริการและเลือกโมเดลหลักก่อน", "Warn");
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
            CornerRadius = new CornerRadius(10),
            Background = Theme.Brush("Panel"),
            BorderBrush = Theme.Brush("Line"),
        };
    }

    // ---------- ขั้น 0: เริ่มใช้งาน (งาน 2) ----------

    private void ProviderStep(StackPanel panel)
    {
        panel.Children.Add(Ui.Hint("เลือกวิธีให้ Mimi คุยกับโมเดล — ใช้แผนรายเดือนที่จ่ายอยู่ก็ได้ ไม่ต้องมี API key · คีย์ (ถ้าใช้) เก็บในเครื่องที่รัน Mimi เท่านั้น"));
        var connected = Connected.ToList();
        if (connected.Count > 0)
        {
            panel.Children.Add(Ui.Pill($"เชื่อมต่อแล้ว: {string.Join(", ", connected.Select(provider => provider.S("name") is { Length: > 0 } name ? name : provider.S("id")))}", "Ok"));
            var model = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "เลือกโมเดลหลักสำหรับแชต" };
            AutomationProperties.SetAutomationId(model, "SetupModel");
            foreach (var (value, label) in lookups.Get("models-only")) model.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            model.SelectedItem = model.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == settings.S("defaults.model"));
            model.SelectionChanged += (_, _) =>
            {
                if (model.SelectedItem is ComboBoxItem item) session.Send(ClientFrames.Json("settings-save", new JsonObject { ["defaults"] = new JsonObject { ["model"] = (string)item.Tag } }));
            };
            panel.Children.Add(Ui.Field("โมเดลหลัก (ใช้กับงานที่ไม่ได้เลือกโมเดลเอง)", model, settings.S("defaults.model").Length == 0 ? "เลือกโมเดลหลักก่อนไปขั้นต่อไป" : null));
        }
        else
        {
            // ขั้น 0 บอกชัดว่ายังขาดอะไร แทนการรอให้กด "ถัดไป" แล้วเจอคำเตือน (งาน ease of use ของ step 0)
            panel.Children.Add(Ui.Pill(settings.ValueKind == JsonValueKind.Object ? "ยังไม่ได้เชื่อมต่อผู้ให้บริการโมเดล — เลือกทางด้านล่าง" : "กำลังโหลดการตั้งค่า…", "Todo"));
        }
        // สองแผนรายเดือนขึ้นก่อน (งาน 2): ทางที่ไม่ต้องแปะคีย์เป็นสิ่งแรกที่เห็น
        panel.Children.Add(ChoiceCard("ใช้ ChatGPT ที่จ่ายอยู่", "เปิดหน้าล็อกอินของ OpenAI ในเบราว์เซอร์ แล้วกลับมาที่นี่",
            Ui.Button("เชื่อมต่อ ChatGPT", () =>
            {
                connecting = true;
                session.Send(ClientFrames.Simple("chatgpt-plan-connect"));
                Note("เปิดหน้าล็อกอินในเบราว์เซอร์… ล็อกอินเสร็จแล้วกลับมาที่นี่", "Muted");
                // ทาง Claude ถาม settings ซ้ำรอบหนึ่งแล้ว ทางนี้ก็ต้องถามด้วย เผื่อ broadcast ตอนเชื่อมต่อสำเร็จมาไม่ถึง
                Later();
            }, "", "SetupChatgptPlan")));
        panel.Children.Add(ChoiceCard("ใช้ Claude ที่จ่ายอยู่", "ต้องติดตั้ง Claude Code และล็อกอินในเครื่องนี้ก่อน — ดูวิธีในคู่มือ",
            Ui.Row(6,
                Ui.Button("เชื่อมต่อ Claude", () =>
                {
                    connecting = true;
                    session.Send(ClientFrames.Json("provider-connect", new JsonObject { ["id"] = "claude-subscription" }));
                    Note("กำลังเชื่อมต่อ…", "Muted");
                    Later();
                }, "", "SetupClaudePlan"),
                new HyperlinkButton { Content = "ดูวิธี", FontSize = 12, Padding = new Thickness(4, 0, 0, 0), NavigateUri = new Uri(GuideUrl) })));
        // ทาง API key พับไว้ (งาน 2): ไม่ยุ่งสายตาคนแรกเริ่ม แต่เดินทางเดิมได้ครบ
        var provider = new ComboBox { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "เช่น anthropic, openai, deepseek" };
        AutomationProperties.SetName(provider, "ผู้ให้บริการ");
        AutomationProperties.SetAutomationId(provider, "SetupProviderBox");
        foreach (var (value, label) in lookups.Get("catalog")) provider.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        var key = new PasswordBox { PlaceholderText = "API key" };
        AutomationProperties.SetName(key, "API key");
        AutomationProperties.SetAutomationId(key, "SetupApiKeyBox");
        var keyForm = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        keyForm.Children.Add(Ui.Hint("anthropic, openai, deepseek, google หรือผู้ให้บริการอื่นที่มี API key ก็ใช้ได้"));
        keyForm.Children.Add(Ui.Field("ผู้ให้บริการ", provider));
        keyForm.Children.Add(Ui.Field("API key", key));
        keyForm.Children.Add(Ui.Button("เชื่อมต่อและดึงโมเดล", () =>
        {
            var id = (provider.SelectedItem as ComboBoxItem)?.Tag as string ?? provider.Text.Trim().ToLowerInvariant();
            if (id.Length == 0)
            {
                Note("เลือกหรือพิมพ์ชื่อผู้ให้บริการก่อน", "Warn");
                return;
            }
            connecting = true;
            session.Send(ClientFrames.Json("provider-connect", new JsonObject { ["id"] = id, ["apiKey"] = key.Password.Length > 0 ? key.Password : null }));
            key.Password = "";
            Note($"กำลังเชื่อมต่อ {id} และดึงรายชื่อโมเดล…", "Muted");
            Later();
        }, "pri", "SetupConnect"));
        var fold = new Expander { Header = "ใช้ผู้ให้บริการอื่น (API key)", IsExpanded = apiKeyOpen, Content = keyForm, HorizontalAlignment = HorizontalAlignment.Stretch };
        fold.Expanding += (_, _) => apiKeyOpen = true;
        fold.Collapsed += (_, _) => apiKeyOpen = false;
        AutomationProperties.SetAutomationId(fold, "SetupApiKey");
        panel.Children.Add(fold);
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
        if (created.Length > 0) panel.Children.Add(Ui.Pill($"สร้าง \"{createdShown}\" แล้ว ✓", "Ok"));
        else if (agents.Count > 0) panel.Children.Add(Ui.Pill($"มีผู้ช่วยอยู่แล้ว: {string.Join(", ", agents.Select(agent => agent.S("displayName") is { Length: > 0 } shown ? shown : agent.S("name")))} — ใช้ตัวที่มีอยู่ได้เลย", "Ok"));
        panel.Children.Add(Ui.Hint("เลือกงานแรกที่อยากให้ช่วย แล้วกด \"ถัดไป\" — ยังไม่อยากเลือกก็กด \"ข้าม / ปิด\" แล้วเริ่มจากหน้าแชตได้"));
        var taken = agents.Select(agent => agent.S("name")).Append("overseer").ToHashSet();
        foreach (var entry in FirstJobs.All)
        {
            var card = ChoiceCard(entry.Title, entry.Description, Ui.Hint($"ต้องใช้: {entry.Needs}", "Faint"));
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
        if (agents.Count > 0 || created.Length > 0 || presets.Count == 0)
        {
            if (presets.Count == 0 && agents.Count == 0 && created.Length == 0) panel.Children.Add(Ui.Hint("กำลังโหลดแบบผู้ช่วยตั้งต้น…", "Faint"));
            panel.Children.Add(Advanced());
            return;
        }
        var chosen = presets.FirstOrDefault(preset => preset.S("id") == job.PresetId);
        if (chosen.ValueKind != JsonValueKind.Object) chosen = presets[0];
        var shown = new TextBox { Text = chosen.S("displayName") };
        AutomationProperties.SetAutomationId(shown, "SetupDisplayName");
        var slugLine = Ui.Hint("");
        void RefreshSlug() => slugLine.Text = $"ชื่อภายใน: {AgentSlug.Unique(AgentSlug.Slug(shown.Text.Trim(), chosen.S("name")), taken)}";
        shown.TextChanged += (_, _) => RefreshSlug();
        RefreshSlug();
        panel.Children.Add(Ui.Field("ชื่อที่แสดง", shown, "ตั้งเป็นภาษาไทยหรือภาษาอะไรก็ได้ — ชื่อภายในสร้างให้เอง"));
        panel.Children.Add(slugLine);
        panel.Children.Add(Ui.Button($"เตรียมผู้ช่วยสำหรับงาน \"{job.Title}\"", () =>
        {
            createdShown = shown.Text.Trim() is { Length: > 0 } typed ? typed : chosen.S("displayName");
            created = AgentSlug.Unique(AgentSlug.Slug(createdShown, chosen.S("name")), taken);
            session.Send(ClientFrames.Json("agent-save", new JsonObject
            {
                ["agent"] = new JsonObject
                {
                    ["name"] = created,
                    ["displayName"] = createdShown,
                    ["description"] = chosen.S("description"),
                    ["systemPrompt"] = chosen.S("systemPrompt"),
                    ["models"] = new JsonObject(),
                    ["tools"] = new JsonArray(chosen.Strings("tools").Select(tool => (JsonNode)tool).ToArray()),
                    ["canMessage"] = new JsonArray(),
                    ["budgets"] = new JsonObject { ["maxRounds"] = 12, ["maxTokens"] = 200000 },
                },
            }));
            Note($"กำลังสร้าง \"{createdShown}\"… (ไปขั้นถัดไปได้เลย)", "Muted");
        }, "pri", "SetupCreateAgent"));
        panel.Children.Add(Advanced());
    }

    /// <summary>
    /// ขั้นสูงของขั้น "งานแรก" (งาน 3): โฟลเดอร์ที่อนุญาตเป็นชิป (เพิ่มด้วยตัวเลือกโฟลเดอร์ของ Windows ไม่ต้องพิมพ์ path)
    /// และ PC agent ของเครื่องนี้ — พับไว้โดยปกติ ไม่บังคับใคร
    /// </summary>
    private Expander Advanced()
    {
        var body = new StackPanel { Spacing = 10, Padding = new Thickness(2, 6, 2, 2) };
        var online = session.PcOnline;
        body.Children.Add(Ui.Pill(online ? "PC agent เชื่อมต่ออยู่ ✓" : $"PC agent ยังไม่ได้เชื่อมต่อ ({app.PcStatus})", online ? "Ok" : "Warn"));
        body.Children.Add(Ui.Section("โฟลเดอร์ที่อนุญาต"));
        body.Children.Add(Ui.Hint("โฟลเดอร์ที่ผู้ช่วยอ่าน/แก้ไฟล์ได้ (บนเครื่องที่รัน Mimi) — ใส่เท่าที่จำเป็น"));
        var chips = new StackPanel { Spacing = 4 };
        var dirs = settings.Strings("allowedDirs").ToList();
        if (dirs.Count == 0) chips.Children.Add(Ui.Hint("ยังไม่มี — กด \"เพิ่มโฟลเดอร์\" (มีไว้เพื่องานไฟล์ ไม่มีก็ทำงานอื่นได้)", "Faint"));
        for (var i = 0; i < dirs.Count; i++)
        {
            var dir = dirs[i];
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = dir, FontSize = 12, Foreground = Theme.Brush("Ink2"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true });
            var remove = new Button { Content = "×", FontSize = 12, MinHeight = 0, Padding = new Thickness(6, 0, 6, 2) };
            ToolTipService.SetToolTip(remove, "เอาโฟลเดอร์นี้ออก");
            AutomationProperties.SetAutomationId(remove, $"SetupRemoveFolder-{i}");
            remove.Click += (_, _) => SaveDirs(dirs.Where(entry => !string.Equals(entry, dir, StringComparison.OrdinalIgnoreCase)));
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            chips.Children.Add(new Border
            {
                Background = Theme.Brush("Panel"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 2, 2, 2),
                Child = row,
            });
        }
        chips.Children.Add(Ui.Button("เพิ่มโฟลเดอร์", PickFolder, "", "SetupAddFolder"));
        body.Children.Add(chips);
        var toggle = new ToggleSwitch { Header = "ให้ Mimi ใช้เครื่องนี้ (PC agent)", IsOn = app.Config.PcAgent.Enabled };
        toggle.Toggled += async (_, _) =>
        {
            await app.SetPcAgent(toggle.IsOn);
            await Task.Delay(1500);
            Paint();
        };
        body.Children.Add(toggle);
        body.Children.Add(Ui.Hint("ให้เฉพาะโฟลเดอร์ที่คุณต้องการให้ Mimi แตะ และ Mimi จะถามก่อนทุกครั้งที่แก้ไฟล์", "Faint"));
        var expander = new Expander { Header = "ขั้นสูง (ไม่บังคับ)", IsExpanded = advancedOpen, Content = body, HorizontalAlignment = HorizontalAlignment.Stretch };
        expander.Expanding += (_, _) => advancedOpen = true;
        expander.Collapsed += (_, _) => advancedOpen = false;
        AutomationProperties.SetAutomationId(expander, "SetupAdvanced");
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
            Note("บันทึกโฟลเดอร์แล้ว", "Ok");
        }
        catch (Exception error)
        {
            Note($"เปิดตัวเลือกโฟลเดอร์ไม่ได้: {error.Message}", "Bad");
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
            panel.Children.Add(Ui.Pill("ยังไม่พร้อม: เชื่อมต่อผู้ให้บริการก่อน", "Warn"));
            panel.Children.Add(Ui.Button("กลับไปขั้น \"เริ่มใช้งาน\"", () => Go(0), "", "SetupBackToProvider"));
            panel.Children.Add(Ui.Hint("เชื่อมต่อและเลือกโมเดลหลักที่ขั้นแรก แล้วกลับมาที่นี่"));
            return;
        }
        var job = FirstJobs.Of(jobKey) ?? FirstJobs.All[0];
        if (agents.Count == 0)
        {
            panel.Children.Add(Ui.Hint("ยังไม่มีผู้ช่วยให้คุยด้วย — ย้อนกลับไปขั้น \"งานแรก\" เพื่อเตรียม หรือกด \"ข้าม / ปิด\" แล้วเริ่มจากหน้าแชต", "Warn"));
            panel.Children.Add(Ui.Button("กลับไปขั้น \"งานแรก\"", () => Go(1), "", "SetupBackToJobs"));
            panel.Children.Add(Ui.Hint($"งานที่เลือกไว้: {job.Title} — {job.Description}", "Faint"));
            return;
        }
        var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var agent in agents) pick.Items.Add(new ComboBoxItem { Content = agent.S("displayName") is { Length: > 0 } shown ? shown : agent.S("name"), Tag = agent.S("name") });
        pick.SelectedItem = pick.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == created) ?? pick.Items[0];
        var text = new TextBox { Text = job.DraftText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
        AutomationProperties.SetName(text, "ข้อความที่จะอยู่ในช่องพิมพ์");
        panel.Children.Add(Ui.Hint("ข้อความจะอยู่ในช่องพิมพ์ให้ตรวจก่อน — Mimi ไม่ส่งแทนคุณ กดส่งเองเมื่อพร้อม"));
        panel.Children.Add(Ui.Field("คุยกับ", pick));
        panel.Children.Add(Ui.Field("ข้อความเริ่มต้นของงาน", text));
        panel.Children.Add(Ui.Button("เปิดแชตพร้อมข้อความนี้", () =>
        {
            session.SetUi("mimi.setupDone", "1");
            app.StartJobChat((string)((ComboBoxItem)pick.SelectedItem!).Tag, text.Text.Trim() is { Length: > 0 } typed ? typed : job.DraftText);
        }, "pri", "SetupTest"));
    }
}
