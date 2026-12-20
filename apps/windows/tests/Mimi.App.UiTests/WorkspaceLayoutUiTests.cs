using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>The Workspace window's three zones: tabs of the dock, the bars between the zones, closing and remembering.</summary>
public sealed partial class SignInChatMusicTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>A mouse move as input (SendInput's way): a window that follows the pointer sees it, as it would a hand's.</summary>
    private static void MoveInput(int x, int y)
    {
        // 76..79 = the virtual screen's left, top, width, height; 0x8000 absolute, 0x4000 virtual desktop, 1 move.
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        mouse_event(0x8000 | 0x4000 | 1, (int)((x - left) * 65535.0 / (width - 1)), (int)((y - top) * 65535.0 / (height - 1)), 0, 0);
    }

    /// <summary>Chooses a tab of the dock: in the strip when it is there, else through the chevron menu of the tabs that did not fit.</summary>
    private static void PressTab(Window workspace, string id)
    {
        if (Find(workspace, $"WorkspaceTab-{id}") is { } tab && !tab.IsOffscreen)
        {
            Press(tab);
            return;
        }
        Press(ById(workspace, "WorkspaceTabMore"));
        Press(Retry(() => app_find(workspace, $"WorkspaceTabMenu-{id}"), $"{id} in the chevron menu"));
    }

    /// <summary>A menu is a popup window of its own, which PrintWindow does not draw: take the screen under the window instead.</summary>
    private static void ScreenShot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is not { Length: > 0 } dir) return;
        Thread.Sleep(600);
        var box = window.BoundingRectangle;
        using var picture = new System.Drawing.Bitmap(box.Width, box.Height);
        using (var pen = System.Drawing.Graphics.FromImage(picture)) pen.CopyFromScreen(box.X, box.Y, 0, 0, picture.Size);
        picture.Save(Path.Combine(dir, $"mimi-ui-{name}.png"));
    }

    private static AutomationElement? app_find(Window workspace, string id) =>
        workspace.FindFirstDescendant(cf => cf.ByAutomationId(id))
        ?? workspace.Automation.GetDesktop().FindFirstDescendant(cf => cf.ByAutomationId(id));

    [CoreFact]
    public void The_workspace_has_three_zones_with_a_dock_of_tabs_and_bars_that_move()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            // The dock opens on the files tab, the one people of the old Workspace know.
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.TreeItem)), "the file tree");
            ById(workspace, "WorkspaceSessionsBar");
            ById(workspace, "WorkspaceDockBar");
            Shot(workspace, "ws-files");

            // The terminal is a tab now: it comes up when the tab is shown, and keeps its shell when it is hidden.
            PressTab(workspace, "terminal");
            var input = Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("Terminal input")), "the terminal", 40);
            Thread.Sleep(2500);
            input.Focus();
            Keyboard.Type("echo KEEP-THIS-SHELL-123");
            Keyboard.Press(VirtualKeyShort.RETURN);
            Thread.Sleep(1200);
            Shot(workspace, "ws-terminal-before");
            PressTab(workspace, "browser");
            Thread.Sleep(800);
            Shot(workspace, "ws-browser");
            Assert.Null(workspace.FindFirstDescendant(cf => cf.ByName("Terminal input")) is { IsOffscreen: false } shown ? shown : null);
            // Three tabs are open to begin with; Changes opens from the top bar, the others from the "+".
            Assert.Null(Find(workspace, "WorkspaceTab-changes"));
            Assert.Null(Find(workspace, "WorkspaceTab-plan"));
            Press(ById(workspace, "WorkspaceChanges"));
            Press(ById(workspace, "WorkspaceTab-changes"));
            Thread.Sleep(600);
            Shot(workspace, "ws-changes");
            Press(ById(workspace, "WorkspaceTabAdd"));
            MenuItem(workspace, "แผน");
            ById(workspace, "WorkspaceTab-plan");
            Thread.Sleep(400);
            Shot(workspace, "ws-plan");
            // Five tabs do not fit 420 px: the chosen one stays, the others that do not fit are behind the chevron.
            var more = Retry(() => Find(workspace, "WorkspaceTabMore"), "the chevron for the tabs that did not fit");
            Press(more);
            if (app_find(workspace, "WorkspaceTabMenu-changes") is null) { Thread.Sleep(1500); Press(more); }
            var inMenu = Retry(() => app_find(workspace, "WorkspaceTabMenu-browser") ?? app_find(workspace, "WorkspaceTabMenu-files") ?? app_find(workspace, "WorkspaceTabMenu-terminal") ?? app_find(workspace, "WorkspaceTabMenu-changes"), "a hidden tab in the chevron menu");
            Shot(workspace, "ws-more-menu");
            Press(inMenu);
            Thread.Sleep(500);
            Shot(workspace, "ws-more-picked");
            PressTab(workspace, "plan");
            // Closing a tab takes it out of the strip and chooses its neighbour; it can be opened again.
            Press(ById(workspace, "WorkspaceTabClose-plan"));
            Retry(() => Find(workspace, "WorkspaceTab-plan") is null ? workspace : null, "the plan tab closed");
            Assert.Null(Find(workspace, "WorkspaceTab-plan"));
            Shot(workspace, "ws-tab-closed");
            PressTab(workspace, "terminal");
            Thread.Sleep(1500);
            Shot(workspace, "ws-terminal-after");

            // A bar: drag the dock's bar to the left by 120 px and the dock gets wider by about that much.
            var bar = ById(workspace, "WorkspaceDockBar");
            var before = bar.BoundingRectangle;
            var middle = new System.Drawing.Point(before.X + before.Width / 2, before.Y + before.Height / 2);
            MoveInput(middle.X, middle.Y);
            Thread.Sleep(150);
            Mouse.Down(MouseButton.Left);
            for (var step = 1; step <= 12; step++)
            {
                MoveInput(middle.X - step * 10, middle.Y);
                Thread.Sleep(30);
            }
            Mouse.Up(MouseButton.Left);
            Thread.Sleep(500);
            var after = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
            Shot(workspace, "ws-dragged");
            System.Diagnostics.Debug.WriteLine($"BAR before={before} after={after} mouse={middle}");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "bar.txt"), $"before={before} after={after} mouse={middle}");
            Assert.InRange(before.X - after.X, 90, 150);
            Shot(workspace, "ws-dragged");

            // Double click = the default width again.
            MoveInput(after.X + after.Width / 2, after.Y + after.Height / 2);
            Thread.Sleep(150);
            for (var click = 0; click < 2; click++)
            {
                Mouse.Down(MouseButton.Left);
                Mouse.Up(MouseButton.Left);
                Thread.Sleep(60);
            }
            Thread.Sleep(500);
            var reset = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
            Assert.InRange(reset.X - after.X, 90, 150);

            // An arrow key on the focused bar: 16 px.
            ById(workspace, "WorkspaceDockBar").Focus();
            Keyboard.Press(VirtualKeyShort.LEFT);
            Thread.Sleep(300);
            var stepped = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
            Assert.InRange(reset.X - stepped.X, 10, 24);

            // The other way: the pointer leaves the bar over the terminal page (a WebView2 takes the pointer from anything
            // that does not hold it). The bar keeps following, to the last pixel.
            var onTerminal = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
            MoveInput(onTerminal.X + onTerminal.Width / 2, onTerminal.Y + 400);
            Thread.Sleep(150);
            Mouse.Down(MouseButton.Left);
            for (var step = 1; step <= 10; step++)
            {
                MoveInput(onTerminal.X + onTerminal.Width / 2 + step * 8, onTerminal.Y + 400);
                Thread.Sleep(30);
            }
            Mouse.Up(MouseButton.Left);
            Thread.Sleep(400);
            var moved = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
            Assert.InRange(moved.X - onTerminal.X, 70, 90);
            Shot(workspace, "ws-dragged-over-terminal");

            // Closing the dock leaves no gap and no floating web page; opening it brings the same shell back.
            Press(ById(workspace, "WorkspaceToggleDock"));
            Retry(() => Find(workspace, "WorkspaceDockBar") is null ? workspace : null, "the dock bar gone with the dock");
            // (UI Automation keeps listing a hidden WebView2; that no page floats over the others is what the picture shows.)
            Shot(workspace, "ws-dock-closed");
            Press(ById(workspace, "WorkspaceToggleSessions"));
            Retry(() => Find(workspace, "WorkspaceSessionsBar") is null ? workspace : null, "the sessions bar gone with the sessions zone");
            Shot(workspace, "ws-all-closed");
            Press(ById(workspace, "WorkspaceToggleSessions"));
            Press(ById(workspace, "WorkspaceToggleDock"));
            ById(workspace, "WorkspaceDockBar");
            Thread.Sleep(1500);
            Shot(workspace, "ws-reopened");

            // A window too narrow for all three zones: the one opened last gives way (the choice stays saved), and it
            // comes back when the window is wide again.
            workspace.Patterns.Transform.Pattern.Resize(820, 700);
            Retry(() => Find(workspace, "WorkspaceDockBar") is null ? workspace : null, "the dock giving way in a narrow window");
            Shot(workspace, "ws-narrow");
            workspace.Patterns.Transform.Pattern.Resize(1380, 860);
            ById(workspace, "WorkspaceDockBar");

            // What was set is remembered: the sessions zone closed, the dock this wide, on the terminal tab; a new window has the same.
            Press(ById(workspace, "WorkspaceToggleSessions"));
            Retry(() => Find(workspace, "WorkspaceSessionsBar") is null ? workspace : null, "the sessions zone closed");
            PressTab(workspace, "terminal");
            Thread.Sleep(500);
            int DockWidth(Window w) => w.BoundingRectangle.Right - ById(w, "WorkspaceDockBar").BoundingRectangle.Right;
            var dockWidth = DockWidth(workspace);
            workspace.Close();
            Thread.Sleep(1500);
            var config = File.ReadAllText(Path.Combine(home, "Roaming", "Mimi", "config.json"));
            Assert.Contains("workspaceLayout", config, StringComparison.Ordinal);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var again = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window again", 30);
            LeaveHome(again);
            ById(again, "WorkspaceDockBar");
            Assert.Null(Find(again, "WorkspaceSessionsBar"));
            Assert.InRange(Math.Abs(DockWidth(again) - dockWidth), 0, 6);
            Retry(() => again.FindFirstDescendant(cf => cf.ByName("Terminal input")), "the terminal tab chosen before", 40);
            Shot(again, "ws-restored");
            again.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-ws-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-ws-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault} rect={element.Properties.BoundingRectangle.ValueOrDefault}"));
                }
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    [CoreFact]
    public void The_chat_header_shows_folder_and_title_and_a_menu_of_session_actions()
    {
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "ไฟล์และเบราว์เซอร์");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);

        // The chat's header: folder / session title and a "…" button whose menu lists what a session can do.
        ById(workspace, "WorkspaceChatTitle");
        Press(ById(workspace, "WorkspaceChatMenu"));
        var openIn = Retry(() => app_find(workspace, "WorkspaceChatMenu-open-in"), "the Open in item");
        Retry(() => app_find(workspace, "WorkspaceChatMenu-pin"), "the Pin item");
        Retry(() => app_find(workspace, "WorkspaceChatMenu-delete"), "the Delete item");
        ScreenShot(workspace, "ws-chat-menu");
        Press(openIn);
        Retry(() => app_find(workspace, "WorkspaceChatMenu-explorer"), "File Explorer under Open in");
        ScreenShot(workspace, "ws-chat-menu-open-in");
        // Escape closes the submenu first, then the menu.
        for (var tries = 0; tries < 4 && app_find(workspace, "WorkspaceChatMenu-pin") is not null; tries++)
        {
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(400);
        }
        Assert.Null(app_find(workspace, "WorkspaceChatMenu-pin"));
        workspace.Close();
    }

    [CoreFact]
    public void The_chat_composer_picks_mode_model_effort_and_project_and_remembers_them()
    {
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "ไฟล์และเบราว์เซอร์");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);
        ById(workspace, "WorkspaceComposer");
        ById(workspace, "WorkspaceUsage");
        Shot(workspace, "ws-composer");

        // effort: Default, Low, High, Max; pick High
        Press(ById(workspace, "WorkspaceEffort"));
        Retry(() => app_find(workspace, "WorkspaceEffort-low"), "the Low effort");
        ScreenShot(workspace, "ws-effort");
        Press(Retry(() => app_find(workspace, "WorkspaceEffort-high"), "the High effort"));
        Retry(() => ById(workspace, "WorkspaceEffort").Name == "ระดับการคิดของโมเดล" ? workspace : null, "the effort button");
        Thread.Sleep(400);

        // mode: five of them, bypass asks first
        Press(ById(workspace, "WorkspaceMode"));
        Retry(() => app_find(workspace, "WorkspaceMode-bypass"), "the Bypass mode");
        ScreenShot(workspace, "ws-mode");
        Press(Retry(() => app_find(workspace, "WorkspaceMode-plan"), "the Plan mode"));
        Thread.Sleep(400);

        // model: a search box and the models the core offers
        Press(ById(workspace, "WorkspaceModel"));
        // Searched for: the list only builds the rows on screen, and a core may hold hundreds of models.
        Retry(() => app_find(workspace, "WorkspaceModelSearch"), "the picker's search box").AsTextBox().Text = "mock-chat";
        var mock = Retry(() => app_find(workspace, "WorkspaceModel-mock/mock-chat"), "the mock model in the picker");
        Shot(workspace, "ws-model");
        ScreenShot(workspace, "ws-model-screen");
        Press(mock);
        Thread.Sleep(500);

        // project: the folder, and a way to add another
        Press(ById(workspace, "WorkspaceProject"));
        Retry(() => app_find(workspace, "WorkspaceProjectAdd"), "Add a project");
        ScreenShot(workspace, "ws-project");
        Keyboard.Press(VirtualKeyShort.ESCAPE);
        Thread.Sleep(400);

        // remembered: the config on disk has the choices
        var config = File.ReadAllText(Path.Combine(home, "Roaming", "Mimi", "config.json"));
        Assert.Contains("\"chatMode\": \"plan\"", config.Replace("\":\"", "\": \""), StringComparison.Ordinal);
        Assert.Contains("high", config, StringComparison.Ordinal);
        Assert.Contains("mock/mock-chat", config, StringComparison.Ordinal);
        Shot(workspace, "ws-composer-picked");
        workspace.Close();
    }

    [CoreFact]
    public void A_message_in_the_workspace_starts_a_code_session_that_streams_its_answer_and_is_listed()
    {
        // The core of this test must allow the temp folder (ALLOWED_DIRS), as apps/windows/README.md says.
        var project = Path.Combine(Path.GetTempPath(), $"mimi-code-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);
            ById(workspace, "WorkspaceNewSession");

            // Nothing is open: the words go to a new session in the project folder.
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "ช่วยแก้ปุ่ม checkout";
            Press(ById(workspace, "WorkspaceSend"));
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceCodeProblem")) is { IsOffscreen: false } problem ? throw new InvalidOperationException(problem.Name) : workspace, "no refusal from the core", 2);

            // The agent's answer streams in as plain text, the words above it, the session in the list and its title in the header.
            Retry(() => TextContaining(workspace, "นี่คือคำตอบทดสอบจาก"), "the streamed answer", 40);
            Retry(() => TextContaining(workspace, "ช่วยแก้ปุ่ม checkout"), "the words that were sent");
            Retry(() => workspace.FindAllDescendants(cf => cf.ByAutomationId("WorkspaceChatTitle")).FirstOrDefault(title => title.Name == "ช่วยแก้ปุ่ม checkout"), "the session's title in the header");
            Retry(() => workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspaceSession-", StringComparison.Ordinal)), "the session in the list");
            ScreenShot(workspace, "ws-code-session");

            // A second message goes into the same session once the first turn is over (Send is Stop while it works); the menu now acts on it.
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the first turn over", 30);
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "อีกข้อ";
            Press(ById(workspace, "WorkspaceSend"));
            Retry(() => TextContaining(workspace, "อีกข้อ"), "the second message", 30);
            Retry(() => workspace.FindAllDescendants(cf => cf.ByAutomationId("WorkspaceLine-reply")).Length >= 2 ? workspace : null, "a second answer", 30);
            Press(ById(workspace, "WorkspaceChatMenu"));
            Press(Retry(() => app_find(workspace, "WorkspaceChatMenu-pin"), "the Pin item"));
            Retry(() => workspace.FindAllDescendants(cf => cf.ByAutomationId("WorkspaceChatTitle")).Length > 0 ? workspace : null, "the header after pinning");
            Thread.Sleep(600);
            ScreenShot(workspace, "ws-code-session-pinned");
            workspace.Close();
        }
        finally
        {
            try
            {
                Directory.Delete(project, true);
            }
            catch (IOException)
            {
            }
        }
    }

    [CoreFact]
    public void In_manual_mode_a_file_write_waits_for_the_permission_card_and_shows_as_a_command_line()
    {
        // Needs the mock LLM of apps/windows/tests/tools (a message with #write-file makes it ask for write_file).
        var project = Path.Combine(Path.GetTempPath(), $"mimi-code-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            // Manual: the agent asks before it writes. (The choice is made before the session exists, so the session starts in it.)
            Press(ById(workspace, "WorkspaceMode"));
            Press(Retry(() => app_find(workspace, "WorkspaceMode-manual"), "the Manual mode"));
            Thread.Sleep(400);
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "#write-file ทำไฟล์โน้ต";
            Press(ById(workspace, "WorkspaceSend"));

            Retry(() => workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal)), "the permission card", 40);
            Assert.False(File.Exists(Path.Combine(project, "note.txt")), "nothing is written before the answer");
            ScreenShot(workspace, "ws-code-permission");
            // The card is drawn again as the turn goes on, so the button is found again for each try.
            Retry(() =>
            {
                var again = workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal));
                if (again is null) return workspace;
                Press(again);
                return null;
            }, "the card answered", 30);

            Retry(() => TextContaining(workspace, "เสร็จแล้วค่ะ"), "the answer after the write", 40);
            Retry(() => TextContaining(workspace, "$ write_file"), "the write as a command line");
            Assert.Equal("hello", File.ReadAllText(Path.Combine(project, "note.txt")));
            Retry(() => workspace.FindAllDescendants().Any(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal)) ? null : workspace, "the card gone once answered");
            // The turn is over and its stored messages have taken the live lines' place: the change and the output are still there.
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the turn over", 30);
            Thread.Sleep(600);
            Retry(() => TextContaining(workspace, "+ hello"), "the change drawn after the turn");
            Retry(() => TextContaining(workspace, "Wrote 5 bytes"), "the output kept after the turn");
            ScreenShot(workspace, "ws-code-command");

            // A long change is cut, and opens with one button.
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "#write-file #long เขียนยาว";
            Press(ById(workspace, "WorkspaceSend"));
            // The change is drawn before the answer, so that it can be read first; then the card is answered.
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceFold")), "the button of the long change", 40);
            Retry(() => workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal)), "the second permission card", 40);
            Retry(() =>
            {
                var again = workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal));
                if (again is null) return workspace;
                Press(again);
                return null;
            }, "the second card answered", 30);
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the second turn over", 30);
            Thread.Sleep(600);
            Assert.Null(TextContaining(workspace, "+ line 30"));
            ScreenShot(workspace, "ws-code-diff-folded");
            Press(ById(workspace, "WorkspaceFold"));
            Retry(() => TextContaining(workspace, "+ line 30"), "the whole change after opening it");
            ScreenShot(workspace, "ws-code-diff-open");
            workspace.Close();
        }
        finally
        {
            try
            {
                Directory.Delete(project, true);
            }
            catch (IOException)
            {
            }
        }
    }

    [CoreFact]
    public void A_plan_the_agent_saves_comes_forward_in_the_plan_tab_and_approving_it_leaves_plan_mode_and_activity_lists_the_calls()
    {
        // Needs the mock LLM of apps/windows/tests/tools (a message with #plan makes it call plan_write).
        var project = Path.Combine(Path.GetTempPath(), $"mimi-code-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            // The test core's nest demo, when it has one: opening its root shows the forks as branches of
            // the rail (the dot of each branch opens that session). Guarded, so a bare core skips it.
            if (WithPrefix(workspace, "WorkspaceSession-").FirstOrDefault(row => row.Properties.AutomationId.Value == "WorkspaceSession-101") is { } nestRoot)
            {
                try
                {
                    Press(nestRoot);
                    // It lives in another folder: keep this window's folder instead of switching.
                    if (Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("เปิดโดยไม่สลับ")) ?? app_find(workspace, "WorkspaceBranch-102"), "the rail or the folder question", 20) is { } first
                        && first.Properties.AutomationId.Value != "WorkspaceBranch-102")
                        Press(first);
                    Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceChatTitle")) is { } title && title.Properties.Name.ValueOrDefault == "Nest root" ? title : null, "the nest session open", 30);
                    Retry(() => app_find(workspace, "WorkspaceBranch-102"), "a branch on the rail", 30);
                    ScreenShot(workspace, "ws-rail-branches");
                    Press(ById(workspace, "WorkspaceNewSession"));
                }
                catch (Exception)
                {
                    ScreenShot(workspace, "ws-rail-branches-failure");
                    var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") ?? Path.GetTempPath();
                    File.WriteAllLines(Path.Combine(dir, "ws-rail-elements.txt"), workspace.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} off={element.Properties.IsOffscreen.ValueOrDefault}"));
                    throw;
                }
            }

            Press(ById(workspace, "WorkspaceMode"));
            Press(Retry(() => app_find(workspace, "WorkspaceMode-plan"), "the Plan mode"));
            Thread.Sleep(400);
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "#plan วางแผนแก้ปุ่ม";
            Press(ById(workspace, "WorkspaceSend"));

            // The plan comes forward by itself: its headings, list items and code, and the Approve button (the session is in plan mode).
            Retry(() => TextContaining(workspace, "แก้ปุ่ม checkout ให้กดซ้ำไม่ได้"), "the plan text in the Plan tab", 40);
            Retry(() => TextContaining(workspace, "button.disabled = true;"), "the plan's code block");
            var approve = ById(workspace, "WorkspacePlanApprove");
            ScreenShot(workspace, "ws-plan-tab");
            Assert.True(Directory.GetFiles(Path.Combine(project)).Length == 0, "a plan is not written into the project");

            // Approve: the session leaves plan mode, so the button goes.
            Press(approve);
            Retry(() =>
            {
                var again = workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspacePlanApprove"));
                return again is null || again.IsOffscreen ? workspace : null;
            }, "the plan approved", 30);

            // The subway rail beside the chat: a dot per thing said, and a dot jumps to its line.
            var station = Retry(() => app_find(workspace, "WorkspaceStation-0"), "a station on the rail", 30);
            Press(station);
            Thread.Sleep(300);

            // Activity: the plan_write call is listed.
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_7);
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceActivity-plan_write")), "plan_write in the activity", 40);
            ScreenShot(workspace, "ws-activity-tab");

            // Usage: the same frame's tokens and cost, as numbers (opened from "+" like the other tabs).
            Press(ById(workspace, "WorkspaceTabAdd"));
            MenuItem(workspace, "การใช้งาน");
            Retry(() => app_find(workspace, "WorkspaceUsageTokens"), "the usage numbers", 30);
            ScreenShot(workspace, "ws-usage-tab");
            // The lower cards (breakdown, turn): fold the three above them, then shoot again.
            foreach (var id in new[] { "WorkspaceUsageCard", "WorkspaceUsageGraphCard", "WorkspaceUsageZonesCard" })
            {
                if (app_find(workspace, id) is { } card && card.Patterns.ExpandCollapse.IsSupported)
                    card.Patterns.ExpandCollapse.Pattern.Collapse();
            }
            Thread.Sleep(500);
            ScreenShot(workspace, "ws-usage-tab-lower");
            workspace.Close();
        }
        finally
        {
            try
            {
                Directory.Delete(project, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-c", "user.name=t", "-c", "user.email=t@t" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit(20000);
    }

    [CoreFact]
    public void The_dock_shows_changed_files_by_folder_open_in_menus_a_browser_hint_and_tab_menus()
    {
        // A small git project: one file committed then changed, a new file in a folder, and a package.json with a dev script.
        var project = Path.Combine(Path.GetTempPath(), $"mimi-ws-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(project, "sub"));
        File.WriteAllText(Path.Combine(project, "a.txt"), "one\n");
        File.WriteAllText(Path.Combine(project, "package.json"), """{"scripts":{"dev":"vite"}}""");
        Git(project, "init", "-q");
        Git(project, "add", "-A");
        Git(project, "commit", "-q", "-m", "first");
        File.WriteAllText(Path.Combine(project, "a.txt"), "one\ntwo\n");
        File.WriteAllText(Path.Combine(project, "sub", "b.txt"), "new\n");
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            // the composer's branch is the project's
            Retry(() => app_find(workspace, "WorkspaceBranch") is { IsOffscreen: false } found ? found : null, "the git branch", 30);

            // Changes: the files by folder, each with its state letter; a click shows that file's diff
            Press(ById(workspace, "WorkspaceChanges"));
            Press(ById(workspace, "WorkspaceTab-changes"));
            Retry(() => app_find(workspace, "WorkspaceChanged-a.txt"), "a.txt among the changes", 30);
            Retry(() => app_find(workspace, "WorkspaceChanged-sub/b.txt"), "sub/b.txt among the changes");
            Assert.Contains("M a.txt", app_find(workspace, "WorkspaceChanged-a.txt")!.Name);
            Assert.Contains("U sub/b.txt", app_find(workspace, "WorkspaceChanged-sub/b.txt")!.Name);
            Press(ById(workspace, "WorkspaceChangesSource"));
            Retry(() => app_find(workspace, "WorkspaceChangesSource-turn"), "the latest-turn source");
            ScreenShot(workspace, "ws-changes-source");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);
            ScreenShot(workspace, "ws-changes-tree");

            // Files: "Open in" and the file's "…" menu
            PressTab(workspace, "files");
            Press(ById(workspace, "WorkspaceOpenIn"));
            Retry(() => app_find(workspace, "WorkspaceOpenIn-powershell"), "PowerShell in Open in");
            Retry(() => app_find(workspace, "WorkspaceOpenIn-copy"), "Copy path in Open in");
            ScreenShot(workspace, "ws-open-in");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);
            Press(ById(workspace, "WorkspaceFileMenu"));
            Retry(() => app_find(workspace, "WorkspaceFileMenu-show"), "Show in File Explorer");
            ScreenShot(workspace, "ws-file-menu");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);

            // Browser: the hint with the dev server of package.json, and the "…" menu
            PressTab(workspace, "browser");
            Thread.Sleep(2500);
            Press(ById(workspace, "WorkspaceDetectDev"));
            Retry(() => app_find(workspace, "WorkspaceRunDev-dev") ?? workspace.FindFirstDescendant(cf => cf.ByName("รัน")), "the Run button of the dev script", 30);
            Shot(workspace, "ws-browser-hint");
            Press(ById(workspace, "WorkspaceBrowserMenu"));
            Retry(() => app_find(workspace, "WorkspaceBrowserMenu-html"), "Open HTML file");
            Retry(() => app_find(workspace, "WorkspaceBrowserMenu-clear"), "Clear browsing data");
            ScreenShot(workspace, "ws-browser-menu");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(300);

            // A tab's right-click menu: close the other tabs
            var files = ById(workspace, "WorkspaceTab-files");
            files.RightClick();
            Retry(() => app_find(workspace, "WorkspaceTabMenuOthers-files"), "Close other tabs");
            ScreenShot(workspace, "ws-tab-menu");
            Press(app_find(workspace, "WorkspaceTabMenuOthers-files")!);
            Retry(() => Find(workspace, "WorkspaceTab-browser") is null ? workspace : null, "the other tabs closed");
            Assert.NotNull(Find(workspace, "WorkspaceTab-files"));
            Assert.Null(Find(workspace, "WorkspaceTab-terminal"));
            workspace.Close();
        }
        finally
        {
            workspaceFolder = null;
        }
    }

    /// <summary>The Firefox that runs with a Mimi profile (the main process of each, not its helpers), by process id.</summary>
    private static HashSet<int> MimiFirefoxes()
    {
        var start = new ProcessStartInfo("powershell", "-NoProfile -Command \"Get-CimInstance Win32_Process -Filter \\\"Name='firefox.exe'\\\" | Where-Object { $_.CommandLine -like '*-profile*workspace-browser*' -and $_.CommandLine -notlike '*-contentproc*' } | ForEach-Object { $_.ProcessId }\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(20000);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => int.TryParse(line.Trim(), out var id) ? id : 0).Where(id => id > 0).ToHashSet();
    }

    /// <summary>A drag by hand: press, move in a few steps, release (a stroke needs the moves in between).</summary>
    private static void DragMouse(int fromX, int fromY, int toX, int toY)
    {
        MoveInput(fromX, fromY);
        Thread.Sleep(80);
        Mouse.Down(MouseButton.Left);
        for (var step = 1; step <= 10; step++)
        {
            MoveInput(fromX + (toX - fromX) * step / 10, fromY + (toY - fromY) * step / 10);
            Thread.Sleep(40);
        }
        Mouse.Up(MouseButton.Left);
    }

    [FirefoxFact]
    public void The_browser_opens_firefox_and_draws_on_a_picture_of_its_window()
    {
        var before = MimiFirefoxes();
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);
            PressTab(workspace, "browser");

            // No engine to choose: Firefox is the browser, and the card says it is not open yet
            Assert.Null(Find(workspace, "WorkspaceEngine"));
            Retry(() => TextContaining(workspace, "Firefox ยังไม่เปิด"), "the card saying Firefox is not open", 30);
            ScreenShot(workspace, "ws-firefox-card");

            // Opening it starts a real Firefox window with Mimi's profile
            ById(workspace, "WorkspaceUrl").AsTextBox().Text = "https://example.com";
            Press(ById(workspace, "WorkspaceGo"));
            Retry(() => TextContaining(workspace, "หน้าต่าง Firefox เปิดอยู่"), "the card saying the Firefox window is open", 60);
            Thread.Sleep(4000);
            workspace.SetForeground();
            LeaveHome(workspace);

            // Draw: a picture of the Firefox window comes up with the tools of the design
            Press(ById(workspace, "WorkspaceAnnotate"));
            var tools = Retry(() => app_find(workspace, "AnnotateSelect"), "the select tool", 30);
            Assert.NotNull(app_find(workspace, "AnnotatePen"));
            Assert.NotNull(app_find(workspace, "AnnotateRectangle"));
            Assert.NotNull(app_find(workspace, "AnnotateText"));
            Assert.NotNull(app_find(workspace, "AnnotateClose"));
            // The picture fills the pane under the address bar: start a little below and inside it.
            var bar = ById(workspace, "WorkspaceUrl").BoundingRectangle;
            int x = bar.X + 20, y = bar.Y + 140;
            Press(app_find(workspace, "AnnotatePen")!);
            DragMouse(x, y, x + 120, y + 40);
            Press(app_find(workspace, "AnnotateRectangle")!);
            DragMouse(x, y + 90, x + 140, y + 150);
            Press(app_find(workspace, "AnnotateText")!);
            Mouse.Click(new System.Drawing.Point(x + 20, y + 200));
            Retry(() => app_find(workspace, "AnnotateTextBox"), "the text box", 10);
            Keyboard.Type("ตรงนี้");
            Keyboard.Press(VirtualKeyShort.ENTER);
            Thread.Sleep(500);
            Assert.Null(app_find(workspace, "AnnotateTextBox"));
            ScreenShot(workspace, "ws-annotate");
            Press(app_find(workspace, "AnnotateClose")!);
            Retry(() => app_find(workspace, "AnnotateSelect") is { IsOffscreen: true } or null ? workspace : null, "the drawing closed");
            workspace.Close();
        }
        finally
        {
            // Only the Firefox this test started: the person's own windows are not touched.
            foreach (var id in MimiFirefoxes().Except(before))
            {
                try { Process.GetProcessById(id).Kill(true); } catch (Exception) { }
            }
        }
    }

    [CoreFact]
    public void The_extensions_menu_lists_mcp_servers_and_skills_with_a_switch_each_that_is_remembered()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ไฟล์และเบราว์เซอร์");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);

            Press(ById(workspace, "WorkspaceExtensions"));
            var skills = Retry(() => app_find(workspace, "WorkspaceExtensions-skills"), "the Skills row", 20);
            Assert.NotNull(app_find(workspace, "WorkspaceExtensions-mcp"));
            skills.Click();
            Retry(() => app_find(workspace, "WorkspaceExtensions-manage-skills"), "Manage skills in the Skills submenu", 20);
            ScreenShot(workspace, "ws-extensions-skills");
            // The skills of the core, each with a switch. A core with none shows the empty line instead (nothing to switch).
            // The lists come from the core a moment after the app connects: give them a few seconds before calling it empty.
            AutomationElement? first = null;
            for (var tries = 0; tries < 16 && first is null; tries++)
            {
                first = workspace.Automation.GetDesktop().FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem))
                    .FirstOrDefault(item => (item.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspaceSkill-", StringComparison.Ordinal));
                if (first is null) Thread.Sleep(500);
            }
            if (first is null)
            {
                Assert.NotNull(app_find(workspace, "WorkspaceExtensions-skills-none"));
                Keyboard.Press(VirtualKeyShort.ESCAPE);
                Keyboard.Press(VirtualKeyShort.ESCAPE);
            }
            else
            {
                var id = first.Properties.AutomationId.Value;
                Assert.Equal(FlaUI.Core.Definitions.ToggleState.On, first.Patterns.Toggle.Pattern.ToggleState.Value);
                first.Click();
                Thread.Sleep(500);
                Keyboard.Press(VirtualKeyShort.ESCAPE);
                Keyboard.Press(VirtualKeyShort.ESCAPE);
                Thread.Sleep(400);

                // Opened again, the same skill is still off
                Press(ById(workspace, "WorkspaceExtensions"));
                Retry(() => app_find(workspace, "WorkspaceExtensions-skills"), "the Skills row again", 20).Click();
                var again = Retry(() => app_find(workspace, id), "the same skill again", 20);
                Assert.Equal(FlaUI.Core.Definitions.ToggleState.Off, again.Patterns.Toggle.Pattern.ToggleState.Value);
                ScreenShot(workspace, "ws-extensions");
                again.Click();   // back on, so the shared test config is as it was
                Thread.Sleep(300);
                Keyboard.Press(VirtualKeyShort.ESCAPE);
                Keyboard.Press(VirtualKeyShort.ESCAPE);
            }
            workspace.Close();
        }
        finally
        {
        }
    }
}
