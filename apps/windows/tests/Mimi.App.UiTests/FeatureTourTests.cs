using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>
/// The pages that came with the Electron-like look: the themes, a chat's own look and its stage,
/// the workflow editor (add a node, link, save, test one node), the setup wizard and the Workspace window.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private static AutomationElement? Find(Window window, string id) => window.FindFirstDescendant(cf => cf.ByAutomationId(id));

    /// <summary>Scrolls to a percent, tolerating a scroll viewer whose content already fits (SetScrollPercent
    /// throws InvalidOperationException there in UIA3 — the tour used to die on it).</summary>
    private static void ScrollTo(AutomationElement element, double verticalPercent)
    {
        try
        {
            if (element.Patterns.Scroll.IsSupported) element.Patterns.Scroll.Pattern.SetScrollPercent(-1, verticalPercent);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OpenAChat(Window window)
    {
        var existing = Retry(() => ById(window, "ChatList").FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) is var rows ? rows : null, "chat rows").FirstOrDefault();
        if (existing is null)
        {
            var newChat = ById(window, "NewChatButton");
            Retry(() => newChat.IsEnabled ? newChat : null, "agents loaded");
            newChat.AsButton().Invoke();
            var agent = Retry(() => app!.GetAllTopLevelWindows(automation).SelectMany(top => top.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))).FirstOrDefault(), "agent in the new-chat list");
            Thread.Sleep(700);
            for (var tries = 0; tries < 4 && Find(window, "Composer") is null; tries++)
            {
                window.SetForeground();
                agent.Click();
                for (var wait = 0; wait < 20 && Find(window, "Composer") is null; wait++) Thread.Sleep(150);
            }
        }
        else
        {
            for (var tries = 0; tries < 4 && Find(window, "Composer") is null; tries++)
            {
                window.SetForeground();
                existing.Click();
                for (var wait = 0; wait < 20 && Find(window, "Composer") is null; wait++) Thread.Sleep(150);
            }
        }
        ById(window, "Composer", 30);
    }

    [CoreFact]
    public void The_new_pages_work_theme_chat_look_workflow_editor_wizard_workspace()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "nav-hub");
            Thread.Sleep(1500);
            Shot(window, "tour-home");

            // Settings → หน้าตา: light, then back to dark.
            ById(window, "SettingsButton").AsButton().Invoke();
            Press(ById(window, "setcard-appearance"));
            Press(ById(window, "theme-light"));
            Thread.Sleep(600);
            Shot(window, "tour-settings-light");
            Press(ById(window, "theme-dark"));
            Thread.Sleep(400);
            ById(window, "BackButton").AsButton().Invoke();
            Press(ById(window, "setcard-system"));
            Thread.Sleep(600);
            Shot(window, "tour-settings-app");
            // Back from the page to the menu of cards, and from the menu to the chat list.
            ById(window, "BackButton").AsButton().Invoke();
            ById(window, "setcard-account");

            // A chat: its own look (light theme, large text) through its settings page (the window is upright).
            ById(window, "BackButton").AsButton().Invoke();
            OpenAChat(window);
            ById(window, "RailButton").AsButton().Invoke();
            // The sessions row: search, new session and the list.
            Press(Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-sessions"))).FirstOrDefault(found => found is not null), "the sessions row"));
            Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-search"))).FirstOrDefault(found => found is not null), "the chat search button", 30);
            Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-new-session"))).FirstOrDefault(found => found is not null), "the new-session button", 30);
            ById(window, "SettingsPageBack").AsButton().Invoke();
            Press(Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-look"))).FirstOrDefault(found => found is not null), "the look row"));
            // The text-size control.
            Press(Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("chat-size-2"))).FirstOrDefault(found => found is not null), "the chat's text size"));
            Thread.Sleep(1200);
            Shot(window, "tour-chat-look");
            // The background picker (preview, type tabs, preset thumbnails) has a page of its own.
            ById(window, "SettingsPageBack").AsButton().Invoke();
            Press(Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-background"))).FirstOrDefault(found => found is not null), "the background row"));
            Thread.Sleep(500);
            var railScroll = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-scroll"))).FirstOrDefault(found => found is not null), "the rail scroll");
            ScrollTo(railScroll, 100);
            Thread.Sleep(500);
            // Pick the in-app backgrounds: the preview grid of presets must appear.
            Press(Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("chat-bg-preset"))).FirstOrDefault(found => found is not null), "the in-app background tab"));
            Thread.Sleep(600);
            var railScrollAgain = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("rail-scroll"))).FirstOrDefault(found => found is not null), "the rail scroll again");
            ScrollTo(railScrollAgain, 100);
            Thread.Sleep(500);
            Shot(window, "tour-chat-bg");
            // Back to the rows, then out of the settings to the chat.
            ById(window, "SettingsPageBack").AsButton().Invoke();
            ById(window, "SettingsPageBack").AsButton().Invoke();
            Thread.Sleep(400);

            // The character screen has only its glass buttons; back to the list for the rest.
            ById(window, "BackButton").AsButton().Invoke();
            ById(window, "ChatList");

            // The agent form's own parts: avatar/portrait previews, emoji sprites and the permission matrix.
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ผู้ช่วย");
            var agentRow = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .FirstOrDefault(button => (button.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("agents-row-", StringComparison.Ordinal)), "an agent row", 30);
            agentRow.AsButton().Invoke();
            Retry(() => TextContaining(window, "รูปของ agent"), "the agent's pictures", 30);
            Retry(() => TextContaining(window, "รูปตามอีโมจิ (sprite)"), "the agent's sprites", 30);
            Retry(() => TextContaining(window, "เครื่องมือ / Quick Work"), "the agent's tools", 30);
            Retry(() => TextContaining(window, "Workflow ของ agent นี้"), "the agent's workflows", 30);
            Retry(() => TextContaining(window, "ข้อมูลผู้ใช้ที่ agent เห็น"), "the profile preview", 30);
            Thread.Sleep(800);
            Shot(window, "tour-agent-form");
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);

            // A new workflow: add a node after the agent, save, test one node alone.
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "งานอัตโนมัติ");
            ById(window, "add-workflows").AsButton().Invoke();
            ById(window, "SaveWorkflow");
            var cards = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Where(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("node-", StringComparison.Ordinal)).ToList() is { Count: 3 } found ? found : null, "the new workflow's three nodes");
            // The workflow's own settings are behind the gear.
            ById(window, "WorkflowSettings").AsButton().Invoke();
            Type(DialogField(window, "ชื่อไฟล์ (a-z, 0-9, -)"), "uitest-" + DateTime.Now.ToString("HHmmss"));
            Thread.Sleep(500); // WinUI raises TextChanged a moment later
            ById(window, "SaveWorkflow").AsButton().Invoke();
            Retry(() => TextContaining(window, "บันทึกแล้ว"), "saved", 30);
            // The "set" node: no model needed to test it.
            ById(window, "AddNode").AsButton().Invoke();
            var group = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window).Select(top => top.FindFirstDescendant(cf => cf.ByName("ข้อมูล").And(cf.ByControlType(ControlType.MenuItem)))).FirstOrDefault(found => found is not null), "the ข้อมูล menu");
            if (group!.Patterns.ExpandCollapse.IsSupported) group.Patterns.ExpandCollapse.Pattern.Expand();
            else group.Click();
            Thread.Sleep(500);
            MenuItem(window, "set (กำหนดค่า)");
            Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Count(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("node-", StringComparison.Ordinal)) == 4 ? window : null, "the added node");
            Type(DialogField(window, "field ที่จะตั้ง (JSON) *"), """{"greeting":"สวัสดี {{ $json.name }}"}""");
            Thread.Sleep(500);
            var test = ById(window, "TestExpander");
            if (test.Patterns.ExpandCollapse.IsSupported) test.Patterns.ExpandCollapse.Pattern.Expand();
            Type(ById(window, "TestInput"), """{"name":"มิมิ"}""");
            Thread.Sleep(300);
            ById(window, "RunNodeTest").AsButton().Invoke();
            Retry(() => TextContaining(window, "ทดสอบผ่าน") ?? TextContaining(window, "node นี้ผิดพลาด"), "the node's test result", 60);
            Thread.Sleep(600);
            Shot(window, "tour-workflow-test");
            Assert.NotNull(TextContaining(window, "ทดสอบผ่าน"));
            ById(window, "SaveWorkflow").AsButton().Invoke();
            Retry(() => TextContaining(window, "บันทึกแล้ว"), "saved again", 30);
            Shot(window, "tour-workflow");
            ById(window, "BackButton").AsButton().Invoke();

            // The setup wizard: three steps now (เริ่มใช้งาน → งานแรก → ลองเลย), then closed.
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ตัวช่วยตั้งค่า");
            ById(window, "setup-step-0");
            Thread.Sleep(800);
            Shot(window, "tour-setup-provider");
            ById(window, "setup-step-1").AsButton().Invoke();
            Thread.Sleep(800);
            Shot(window, "tour-setup-jobs");
            ById(window, "setup-step-2").AsButton().Invoke();
            Thread.Sleep(800);
            Shot(window, "tour-setup-try");
            // ขั้น "ลองเลย": ข้อความของงานอยู่ในช่องพิมพ์แล้ว แต่ไม่มีอะไรถูกส่งไปเอง (งาน 1)
            ById(window, "SetupTest").AsButton().Invoke();
            var composer = ById(window, "Composer", 30);
            Retry(() => (composer.AsTextBox().Text ?? "").Contains("ช่วยร่างคำตอบลูกค้า", StringComparison.Ordinal) ? composer : null, "the job's draft in the composer", 30);
            Thread.Sleep(1500);
            Shot(window, "tour-setup-drafted");
            // ไม่มี bubble ของข้อความนี้ (ส่งแล้วจะมี) และไม่มีคำตอบกำลังมา
            Assert.Null(window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? "").Contains("ช่วยร่างคำตอบลูกค้า", StringComparison.Ordinal)));
            Assert.Null(TextContaining(window, "กำลังตอบ"));
            ById(window, "BackButton").AsButton().Invoke();
            ById(window, "ChatList");

            // The Workspace window: the folder tree and a live terminal.
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            LeaveHome(workspace);
            // The dock opens on the files tab; the terminal is a tab of it now.
            Press(ById(workspace, "WorkspaceTab-terminal"));
            // xterm.js is up when its input is (UI Automation does not reach the labels beside a WebView2 reliably).
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("Terminal input")), "the terminal", 30);
            Thread.Sleep(3000);
            Shot(workspace, "tour-workspace");
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                WindowShot.Save(window, Path.Combine(dir, "mimi-ui-tour-failure.png"));
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Where(top => top.Title != window.Title).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-tour-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-tour-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}"));
                }
                File.WriteAllLines(Path.Combine(dir, "mimi-ui-tour-failure.txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault}"));
            }
            catch (Exception)
            {
            }
            throw;
        }
    }
}
