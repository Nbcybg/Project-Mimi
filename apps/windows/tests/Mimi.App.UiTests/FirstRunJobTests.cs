using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.UIA3;

namespace Mimi.App.UiTests;

/// <summary>
/// Skips unless the core is the first-run stand-in: a provider with no key yet and no agent and no
/// chat (MIMI_UI_TEST_FIRST_RUN=1 — apps/windows/README.md's test core with MOCK_API_KEY left OUT
/// of the core's environment and an empty user folder; the mock accepts any key once typed).
/// </summary>
public sealed class FirstRunFactAttribute : FactAttribute
{
    public FirstRunFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_FIRST_RUN") != "1")
        {
            Skip = "set MIMI_UI_TEST_FIRST_RUN=1 with a core whose provider has no key yet";
        }
    }
}

/// <summary>
/// เส้นทาง "เปิดแอปแล้วได้งานภายใน 3 นาที" (รอบ 1 งาน 1–5) กับสถานะ first run จริง: ตัวช่วยตั้งค่าเปิดเองเป็น
/// 3 ขั้น → ข้ามไปก่อน หน้าแชตว่างเป็นการ์ดงาน กดแล้วได้ข้อความบอกทาง (ยังไม่มีผู้ให้บริการ) → เข้าตัวช่วยอีกครั้ง
/// ต่อผู้ให้บริการ → เลือกงาน ตั้งชื่อไทย สร้างผู้ช่วย (slug ให้เอง) → ลองเลย: ข้อความอยู่ในช่องพิมพ์ ไม่มีอะไรส่งเอง
/// กดส่งเองแล้วได้คำตอบ → ปิดแอปเปิดใหม่ ไม่เปิดตัวช่วยซ้ำ (mimi.setupDone ของบัญชี)
/// </summary>
public sealed partial class FirstRunJobTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), "mimi-ui-firstrun-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly UIA3Automation automation = new();
    private Application? app;

    private static string AppExe()
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_APP") is { Length: > 0 } exe) return exe;
        var root = AppContext.BaseDirectory;
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
        {
            var built = Path.Combine(dir.FullName, "src", "Mimi.App", "bin");
            if (Directory.Exists(built)) return Directory.GetFiles(built, "Mimi.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        }
        throw new FileNotFoundException("Mimi.exe not built (dotnet build src/Mimi.App)");
    }

    private Window Launch(bool sameHome)
    {
        Directory.CreateDirectory(Path.Combine(home, "Roaming", "Mimi"));
        if (!File.Exists(Path.Combine(home, "Roaming", "Mimi", "config.json")))
        {
            File.WriteAllText(Path.Combine(home, "Roaming", "Mimi", "config.json"), """{"server":"","pcAgent":{"enabled":false,"autoOn":1}}""");
        }
        var start = new ProcessStartInfo(AppExe()) { UseShellExecute = false };
        start.Environment["MIMI_WINDOWS_HOME"] = home;
        if (Environment.GetEnvironmentVariable("MIMI_DEBUG_LOG") is { Length: > 0 } log) start.Environment["MIMI_DEBUG_LOG"] = log;
        app = Application.Launch(start);
        return Retry(() => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)), "main window");
    }

    private static T Retry<T>(Func<T?> find, string what, int seconds = 20) where T : class
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            try
            {
                if (find() is { } found) return found;
            }
            catch (Exception) when (DateTime.UtcNow < end)
            {
            }
            if (DateTime.UtcNow > end) throw new TimeoutException($"not found: {what}");
            Thread.Sleep(200);
        }
    }

    private static AutomationElement ById(Window window, string id, int seconds = 20) =>
        Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId(id)), id, seconds);

    private static AutomationElement ByName(Window window, string name, int seconds = 20) =>
        Retry(() => window.FindFirstDescendant(cf => cf.ByName(name)), name, seconds);

    private static AutomationElement? TextContaining(Window window, string part) =>
        window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? "").Contains(part, StringComparison.Ordinal));

    private static void Type(AutomationElement box, string text)
    {
        box.Focus();
        box.AsTextBox().Text = text;
    }

    /// <summary>A picture of a page, when MIMI_UI_TEST_SHOTS names a folder for them.</summary>
    private static void Shot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is not { Length: > 0 } dir) return;
        Thread.Sleep(600);
        WindowShot.Save(window, Path.Combine(dir, $"mimi-ui-{name}.png"));
    }

    private void SignIn(Window window)
    {
        Type(ById(window, "ServerBox"), Environment.GetEnvironmentVariable("MIMI_UI_TEST_CORE")!);
        ById(window, "CheckButton").AsButton().Invoke();
        Type(ById(window, "TokenBox"), Environment.GetEnvironmentVariable("MIMI_UI_TEST_TOKEN")!);
        ById(window, "SignInButton").AsButton().Invoke();
        // On a first run the setup wizard takes over as soon as the server says it cannot chat yet, which can be
        // before the chat list is ever seen.
        Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("ChatList"))
            ?? window.FindFirstDescendant(cf => cf.ByAutomationId("setup-step-0"))
            ?? (window.FindFirstDescendant(cf => cf.ByAutomationId("ConnectError")) is { } error && !string.IsNullOrEmpty(error.Properties.Name.ValueOrDefault) ? throw new InvalidOperationException($"sign-in: {error.Properties.Name.ValueOrDefault}") : null), "ChatList", 30);
    }

    private void DialogButton(Window window, string text)
    {
        Retry(() => window.FindFirstDescendant(cf => cf.ByName(text).And(cf.ByControlType(ControlType.Button))), $"button {text}", 30).AsButton().Invoke();
    }

    [FirstRunFact]
    public void First_run_three_steps_a_job_and_an_answer_within_three_minutes()
    {
        var window = Launch(sameHome: false);
        try
        {
            SignIn(window);

            // First run (ยังแชตไม่ได้): ตัวช่วยตั้งค่าเปิดเอง — 3 ขั้น ไม่ใช่ 5
            ById(window, "setup-step-0", 30);
            ById(window, "setup-step-1");
            ById(window, "setup-step-2");
            Assert.Null(window.FindFirstDescendant(cf => cf.ByAutomationId("setup-step-3")));
            Shot(window, "firstrun-provider");

            // ข้ามไปก่อน: หน้าแชตว่างเป็นการ์ดงาน ไม่ใช่หน้าตัน (งาน 5)
            ById(window, "SetupClose").AsButton().Invoke();
            ById(window, "ChatList");
            Retry(() => TextContaining(window, "เริ่มจากงานที่อยากให้ช่วย"), "the empty-chat heading", 30);
            ById(window, "FirstJobReply", 30);
            ById(window, "FirstJobEmail");
            ById(window, "FirstJobFiles");
            ById(window, "FirstJobContent");
            ById(window, "EmptySetupButton");
            Assert.NotNull(TextContaining(window, "ใช้เวลาไม่ถึง 3 นาที"));
            Shot(window, "firstrun-empty-jobs");

            // กดการ์ดงานตอนยังไม่มีผู้ให้บริการ: บอกเหตุพร้อมปุ่มไปตั้งค่า — หน้าแชตยังอยู่ ไม่ crash
            ById(window, "FirstJobReply").AsButton().Invoke();
            Retry(() => TextContaining(window, "เชื่อมต่อผู้ให้บริการก่อน แล้วกลับมาเริ่มงานนี้"), "the not-ready dialog", 30);
            Shot(window, "firstrun-notready-dialog");
            DialogButton(window, "ปิด");
            ById(window, "ChatList");

            // ปุ่มเล็กพากลับเข้าตัวช่วยตั้งค่า (เปิดใหม่ได้ทุกเมื่อ — งาน 1)
            ById(window, "EmptySetupButton").AsButton().Invoke();
            ById(window, "setup-step-0", 30);

            // ต่อผู้ให้บริการด้วย API key (ทางหลัก) — แผนรายเดือนอยู่ด้านล่างและมีคำเตือน
            var fold = ById(window, "SetupApiKey", 30);
            if (fold.Patterns.ExpandCollapse.IsSupported && fold.Patterns.ExpandCollapse.Pattern.ExpandCollapseState != FlaUI.Core.Definitions.ExpandCollapseState.Expanded)
                fold.Patterns.ExpandCollapse.Pattern.Expand();
            // the catalog (models.dev) is offline: click the combo like a person and type the id — reading the
            // box back makes sure the keystrokes landed (an open popup or a lost focus would eat them)
            window.SetForeground();
            var combo = ById(window, "SetupProviderBox", 30);
            string ComboText() => (window.FindFirstDescendant(cf => cf.ByAutomationId("EditableText"))?.AsTextBox().Text) ?? "";
            for (var tries = 0; tries < 3 && ComboText() != "mock"; tries++)
            {
                if (tries > 0)
                {
                    Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
                    Thread.Sleep(200);
                }
                combo.Click();
                Thread.Sleep(300);
                Keyboard.Type("mock");
                Thread.Sleep(400);
            }
            Retry(() => ComboText() == "mock" ? window : null, "the provider id \"mock\" in the combo", 10);
            ById(window, "SetupApiKeyBox", 30).Click();
            Thread.Sleep(200);
            ById(window, "SetupApiKeyBox").Click();
            Thread.Sleep(200);
            Keyboard.Type("x");
            ById(window, "SetupConnect").AsButton().Invoke();
            Shot(window, "firstrun-connecting");

            // เชื่อมต่อแล้ว: pill สถานะ + โมเดลหลัก แล้วไปขั้น "งานแรก" ได้
            ById(window, "SetupModel", 30);
            Retry(() => TextContaining(window, "เชื่อมต่อแล้ว"), "the connected pill", 30);
            // A fresh install has no main model yet: "next" stays here and says so, instead of a first message that fails.
            Assert.Null(TextContaining(window, "example/example"));
            ById(window, "SetupNext").AsButton().Invoke();
            Thread.Sleep(600);
            Assert.Null(window.FindFirstDescendant(cf => cf.ByAutomationId("SetupJobReply")));
            Shot(window, "firstrun-model-missing");
            ById(window, "SetupModel").AsButton().Invoke();
            Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("SetupModel-mock/mock-chat"))).FirstOrDefault(row => row is not null), "the model in the list", 30).AsButton().Invoke();
            Thread.Sleep(1500);
            Shot(window, "firstrun-model-chosen");
            ById(window, "SetupNext").AsButton().Invoke();
            ById(window, "SetupJobReply", 30);
            ById(window, "SetupJobEmail");
            ById(window, "SetupJobFiles");
            ById(window, "SetupJobContent");
            Assert.NotNull(TextContaining(window, "ต้องใช้: ผู้ช่วยเลขา"));
            Assert.NotNull(TextContaining(window, "ต้องใช้: ผู้ช่วยจัดการเครื่อง"));
            Shot(window, "firstrun-jobs");

            // ชื่อที่แสดงภาษาไทยได้ และชื่อภายใน (slug) สร้างให้เองจากชื่อของแบบตั้งต้น (งาน 4)
            Type(ById(window, "SetupDisplayName"), "ผู้ช่วยร้านกาแฟ");
            Thread.Sleep(500); // TextChanged runs a moment later
            Assert.NotNull(TextContaining(window, "ชื่อภายใน: mimi"));
            ById(window, "SetupCreateAgent").AsButton().Invoke();
            Retry(() => TextContaining(window, "สร้าง \"ผู้ช่วยร้านกาแฟ\" แล้ว ✓"), "the created pill", 30);

            // ขั้น "ลองเลย": ข้อความของงานอยู่ในช่องพิมพ์แล้ว — ไม่มีอะไรถูกส่งไปเอง (งาน 1)
            ById(window, "setup-step-2").AsButton().Invoke();
            Shot(window, "firstrun-try");
            ById(window, "SetupTest", 30).AsButton().Invoke();
            var composer = ById(window, "Composer", 30);
            Retry(() => (composer.AsTextBox().Text ?? "").Contains("ช่วยร่างคำตอบลูกค้า", StringComparison.Ordinal) ? composer : null, "the job's draft in the composer", 30);
            Thread.Sleep(1200);
            Shot(window, "firstrun-drafted");
            Assert.Null(window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? "").Contains("ช่วยร่างคำตอบลูกค้า", StringComparison.Ordinal)));
            Assert.Null(TextContaining(window, "กำลังตอบ"));

            // กดส่งเอง → ได้คำตอบ: ครบเรื่อง "เปิดแอปแล้วได้งานภายใน 3 นาที"
            ById(window, "SendButton").AsButton().Invoke();
            Retry(() => TextContaining(window, "คำตอบทดสอบ"), "the answer after sending it myself", 60);
            Shot(window, "firstrun-answered");

            // ปิดแอปแล้วเปิดใหม่ (โฮมเดิม บัญชีเดิม): ไม่เปิดตัวช่วยซ้ำ — mimi.setupDone จำไว้ที่บัญชี
            app!.Kill();
            app.Dispose();
            app = null;
            Thread.Sleep(800);
            var again = Launch(sameHome: true);
            Retry(() => again.FindFirstDescendant(cf => cf.ByAutomationId("ChatList")) is not null ? again : null, "ChatList after relaunch", 30);
            Thread.Sleep(2500); // the settings frame of the new run would open the wizard if it were still offered
            Assert.Null(again.FindFirstDescendant(cf => cf.ByAutomationId("setup-step-0")));
            Shot(again, "firstrun-relaunch");
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                WindowShot.Save(window, Path.Combine(dir, "mimi-ui-firstrun-failure.png"));
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-firstrun-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}"));
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            app?.Kill();
        }
        catch (Exception)
        {
        }
        app?.Dispose();
        automation.Dispose();
        Thread.Sleep(500);
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_KEEP") == "1") return;
        try
        {
            Directory.Delete(home, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
