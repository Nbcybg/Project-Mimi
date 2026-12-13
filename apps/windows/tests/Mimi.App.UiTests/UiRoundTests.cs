using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>The 2026-12-13 UI round (slash picker, skill/tool status, drag-drop, the virtualized
/// capability-filtered model picker) against a test core with the mock LLM: the parts that had
/// only ever been compiled, never driven. Shots land in MIMI_UI_TEST_SHOTS.</summary>
public sealed partial class SignInChatMusicTests
{
    private static string RunPowerShell(string command, string? stdin = null)
    {
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"{command}\"")
        {
            UseShellExecute = false,
            RedirectStandardInput = stdin is not null,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    private static void SetClipboard(string text) =>
        RunPowerShell("[Console]::In.ReadToEnd() | Set-Clipboard", text);

    private static string GetClipboard() => RunPowerShell("Get-Clipboard -Raw").TrimEnd('\r', '\n');

    /// <summary>A real mouse drag in steps, dwelling at the end so the drop target's DragOver settles.</summary>
    private static void DragMouse(System.Drawing.Point from, System.Drawing.Point to)
    {
        MoveInput(from.X, from.Y);
        Thread.Sleep(200);
        Mouse.Down(MouseButton.Left);
        for (var step = 1; step <= 24; step++)
        {
            MoveInput(from.X + (to.X - from.X) * step / 24, from.Y + (to.Y - from.Y) * step / 24);
            Thread.Sleep(45);
        }
        Thread.Sleep(700);
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(500);
    }

    private static void Wheel(int notches)
    {
        mouse_event(0x0800, 0, 0, (uint)(notches * 120), 0);
        Thread.Sleep(200);
    }

    /// <summary>Asks for the front, gently (the suite's usual SetForeground), and stops the test
    /// unless this window actually got it: real mouse/keyboard input must never land in whatever
    /// else is on screen (a game, someone's work). Run these on a free desktop.</summary>
    private static void Activate(Window window, string what)
    {
        window.SetForeground();
        Thread.Sleep(350);
        Assert.True(GetForegroundWindow() == window.Properties.NativeWindowHandle.Value,
            $"the window must be in front for {what} (something else is on screen; stopping instead of typing into it)");
    }

    /// <summary>A real mouse click at an element's centre (FlaUI's Click has no clickable point for some WinUI boxes).</summary>
    private static void ClickAt(AutomationElement element)
    {
        var rect = element.BoundingRectangle;
        MoveInput(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        Thread.Sleep(150);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(60);
        Mouse.Up(MouseButton.Left);
        Thread.Sleep(300);
    }

    private Window OpenWorkspace(Window window)
    {
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "ไฟล์และเบราว์เซอร์");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        Thread.Sleep(600);
        LeaveHome(workspace);
        return workspace;
    }

    private AutomationElement FindEverywhere(Window main, string id, int seconds = 30) =>
        Retry(() => app!.GetAllTopLevelWindows(automation).Append(main)
            .Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId(id)))
            .FirstOrDefault(found => found is not null), id, seconds);

    private AutomationElement? FindTextEverywhere(Window main, string text) =>
        app!.GetAllTopLevelWindows(automation).Append(main)
            .Select(top => top.FindFirstDescendant(cf => cf.ByName(text).And(cf.ByControlType(ControlType.Text))))
            .FirstOrDefault(found => found is not null);

    [CoreFact]
    public void The_terminal_pastes_with_Ctrl_V_and_copies_a_selection_with_Ctrl_C()
    {
        var name = $"mimi-term-{Guid.NewGuid().ToString("N")[..6]}";
        var project = Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        var clipboardBefore = GetClipboard();
        try
        {
            SignIn(window);
            var workspace = OpenWorkspace(window);
            PressTab(workspace, "terminal");
            var input = Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("Terminal input")), "the terminal", 40);
            Thread.Sleep(2500);

            // Ctrl+V pastes the clipboard into the shell (a file appears only if the whole line arrived).
            SetClipboard("echo PASTED-OK-123 | Out-File -Encoding ascii paste-ok.txt");
            // In front first (Activate stops the test otherwise), then click in to focus xterm.
            Activate(workspace, "the paste into the terminal");
            ClickAt(input);
            Thread.Sleep(200);
            Activate(workspace, "the paste into the terminal");
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
            Thread.Sleep(400);
            Keyboard.Press(VirtualKeyShort.RETURN);
            var pasted = Path.Combine(project, "paste-ok.txt");
            Retry(() => File.Exists(pasted) ? workspace : null, "the pasted line ran in the shell", 20);
            Assert.Equal("PASTED-OK-123", File.ReadAllText(pasted).Trim());

            // Ctrl+C copies the selected output instead of interrupting: select the echo line by dragging.
            Keyboard.Type("cls");
            Keyboard.Press(VirtualKeyShort.RETURN);
            Thread.Sleep(900);
            Keyboard.Type("echo COPY-ME-456");
            Keyboard.Press(VirtualKeyShort.RETURN);
            Thread.Sleep(1200);
            SetClipboard("sentinel-not-copied");
            // From the terminal's own corner: "Terminal input" is xterm's hidden box, which sits at the cursor.
            var rect = ById(workspace, "WorkspaceTerminal").BoundingRectangle;
            DragMouse(new System.Drawing.Point(rect.X + 14, rect.Y + 12), new System.Drawing.Point(rect.X + 340, rect.Y + 130));
            Thread.Sleep(250);
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_C);
            Thread.Sleep(600);
            Assert.Contains("COPY-ME-456", GetClipboard());
            ScreenShot(workspace, "ws-terminal-copy");
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-terminal-failure-{index}.png"));
                }
            }
            catch (Exception)
            {
            }
            throw;
        }
        finally
        {
            SetClipboard(clipboardBefore);
            try { Directory.Delete(project, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [CoreFact]
    public void The_wide_chat_panel_tools_tab_and_slash_picker_work()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            window.Patterns.Transform.Pattern.Resize(1440, 920);
            window.Patterns.Transform.Pattern.Move(10, 10);
            Thread.Sleep(900);
            // Open the test agent's chat by selecting its row (a plain click on the flyout's first
            // item has no clickable point in this build).
            var existing = window.FindFirstDescendant(cf => cf.ByAutomationId("ChatList"))?
                .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).FirstOrDefault();
            if (existing is not null)
            {
                for (var tries = 0; tries < 4 && Find(window, "Composer") is null; tries++)
                {
                    window.SetForeground();
                    if (existing.Patterns.SelectionItem.IsSupported) existing.Patterns.SelectionItem.Pattern.Select();
                    else if (existing.Patterns.Invoke.IsSupported) existing.Patterns.Invoke.Pattern.Invoke();
                    else existing.Click();
                    for (var wait = 0; wait < 20 && Find(window, "Composer") is null; wait++) Thread.Sleep(150);
                }
            }
            else
            {
                ById(window, "NewChatButton").AsButton().Invoke();
                var agent = Retry(() => app!.GetAllTopLevelWindows(automation).Append(window)
                    .SelectMany(top => top.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
                    .FirstOrDefault(item => (item.Properties.Name.ValueOrDefault ?? "").Contains("test", StringComparison.Ordinal)), "the test agent in the new-chat list", 30);
                Thread.Sleep(700);
                for (var tries = 0; tries < 4 && Find(window, "Composer") is null; tries++)
                {
                    window.SetForeground();
                    if (agent.Patterns.SelectionItem.IsSupported) agent.Patterns.SelectionItem.Pattern.Select();
                    else if (agent.Patterns.Invoke.IsSupported) agent.Patterns.Invoke.Pattern.Invoke();
                    else agent.Click();
                    for (var wait = 0; wait < 20 && Find(window, "Composer") is null; wait++) Thread.Sleep(150);
                }
            }
            ById(window, "Composer", 30);
            Thread.Sleep(800);

            // "/" lists commands and this chat's skills; picking the ready skill fills the composer.
            // Setting the text through UIA leaves the caret at 0, where no slash list opens.
            // Pasting "/" with Ctrl+V is a real keystroke whose caret lands after the slash,
            // whatever the keyboard layout does to a typed "/".
            var composer = ById(window, "Composer", 30);
            void PasteSlash()
            {
                Type(composer, "");
                SetClipboard("/");
                // In front first (Activate stops the test otherwise), click in as a person would, paste.
                Activate(window, "the paste into the composer");
                ClickAt(composer);
                Thread.Sleep(200);
                Activate(window, "the paste into the composer");
                Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
                Thread.Sleep(600);
            }
            PasteSlash();
            var ready = Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("slash-alpha-note")), "the alpha skill in the slash list", 20);
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("slash-beta-toolkit")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("slash-new")));
            ready.AsButton().Invoke();
            Retry(() => (composer.AsTextBox().Text ?? "") == "/alpha-note " ? composer : null, "the skill in the composer", 10);
            Shot(window, "chat-slash");

            // "/tools" in a wide window opens the floating panel on its tools tab, not a full page.
            PasteSlash();
            var tools = Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("slash-tools")), "the tools command in the slash list", 20);
            tools.AsButton().Invoke();
            Retry(() => FindTextEverywhere(window, "alpha-note"), "the tools tab with the agent's skill", 30);
            Assert.Null(Find(window, "SettingsPageBack"));
            Assert.NotNull(FindTextEverywhere(window, "beta-toolkit"));
            var on = new[] { "เปิดอยู่", "On" }.Any(words => FindTextEverywhere(window, words) is not null);
            var available = new[] { "มีแล้ว ยังไม่เปิด", "Installed, not given" }.Any(words => FindTextEverywhere(window, words) is not null);
            Assert.True(on, "alpha-note shows as on");
            Assert.True(available, "beta-toolkit shows as installed but not given");
            Assert.NotNull(FindEverywhere(window, "tools-manage-agent", 10));
            ScreenShot(window, "wide-tools-slash");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(600);

            // The same tab from the header button: it starts on status, then switches.
            Type(composer, "");
            ById(window, "RailButton").AsButton().Invoke();
            Thread.Sleep(900);
            var tab = FindEverywhere(window, "rail-tools");
            Press(tab);
            Retry(() => FindTextEverywhere(window, "alpha-note"), "the tools tab from the panel button", 30);
            ScreenShot(window, "wide-tools-tab");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Thread.Sleep(400);
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-tools-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-tools-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault} rect={element.Properties.BoundingRectangle.ValueOrDefault} enabled={element.Properties.IsEnabled.ValueOrDefault}"));
                }
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    [CoreFact]
    public void The_workspace_extensions_menu_names_what_the_session_used_and_lists_every_skill()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            var workspace = OpenWorkspace(window);
            Press(ById(workspace, "WorkspaceExtensions"));
            var used = Retry(() => app_find(workspace, "WorkspaceExtensions-used"), "the used line of the extensions menu", 20);
            var words = used.Properties.Name.ValueOrDefault ?? "";
            Assert.True(
                words.Contains("ยังไม่ได้ใช้", StringComparison.Ordinal) || words.Contains("ใช้แล้ว", StringComparison.Ordinal)
                || words.Contains("No skill", StringComparison.Ordinal) || words.Contains("Used:", StringComparison.Ordinal),
                $"the used line says where the session stands (was: {words})");
            Retry(() => app_find(workspace, "WorkspaceExtensions-skills"), "the Skills row", 20).Click();
            Retry(() => app_find(workspace, "WorkspaceSkill-alpha-note"), "alpha-note in the skills submenu", 30);
            Assert.NotNull(app_find(workspace, "WorkspaceSkill-beta-toolkit"));
            ScreenShot(workspace, "ws-extensions-used");
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            Keyboard.Press(VirtualKeyShort.ESCAPE);
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try { FlaUI.Core.Capturing.Capture.Screen().ToFile(Path.Combine(dir, "mimi-ui-ext-used-failure.png")); } catch (Exception) { }
            throw;
        }
    }

    [CoreFact]
    public void The_workflow_canvas_drags_a_node_pans_on_empty_ground_and_zooms_on_the_wheel()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            window.Patterns.Transform.Pattern.Resize(1440, 920);
            window.Patterns.Transform.Pattern.Move(10, 10);
            Thread.Sleep(600);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "งานอัตโนมัติ");
            ById(window, "add-workflows").AsButton().Invoke();
            Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                .Count(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("node-", StringComparison.Ordinal)) == 3 ? window : null, "the new workflow's nodes", 30);
            Thread.Sleep(1200);
            // In front first (Activate stops the test otherwise), then a real click on the canvas.
            Activate(window, "mouse drags on the workflow canvas");
            var canvas0 = ById(window, "WorkflowCanvas").BoundingRectangle;
            MoveInput(canvas0.X + canvas0.Width / 2, canvas0.Y + canvas0.Height / 2);
            Thread.Sleep(150);
            Mouse.Down(MouseButton.Left);
            Mouse.Up(MouseButton.Left);
            Thread.Sleep(400);

            AutomationElement Node() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                .First(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("node-", StringComparison.Ordinal));
            System.Drawing.Point Centre(AutomationElement element)
            {
                var r = element.BoundingRectangle;
                return new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            }

            // Drag a node: its card follows the pointer.
            var node = Node();
            var beforeDrag = node.BoundingRectangle;
            DragMouse(Centre(node), new System.Drawing.Point(Centre(node).X + 70, Centre(node).Y + 50));
            Retry(() =>
            {
                var now = Node().BoundingRectangle;
                return Math.Abs(now.X - beforeDrag.X) >= 35 && Math.Abs(now.Y - beforeDrag.Y) >= 20 ? window : null;
            }, "the node moved by the drag", 15);
            Shot(window, "workflow-node-dragged");

            // Wheel over the canvas zooms: the same card gets wider on screen. The pointer is on the card, so
            // the zoom keeps it in view (a card pushed off the canvas reports a clipped, smaller rectangle).
            var canvasRect = ById(window, "WorkflowCanvas").BoundingRectangle;
            var stray = Node().BoundingRectangle;
            MoveInput(Centre(Node()).X, Centre(Node()).Y);
            Thread.Sleep(200);
            for (var i = 0; i < 3; i++) Wheel(1);
            Thread.Sleep(700);
            var zoomed = Node().BoundingRectangle;
            Assert.True(zoomed.Width > stray.Width * 1.25, $"the wheel zoomed the canvas (card {stray.Width}px -> {zoomed.Width}px)");
            Shot(window, "workflow-zoomed");

            // Dragging empty canvas pans: every card shifts together.
            var empty = default(System.Drawing.Point);
            var foundEmpty = false;
            for (var y = canvasRect.Y + 24; y < canvasRect.Bottom - 24 && !foundEmpty; y += 36)
            {
                for (var x = canvasRect.X + 24; x < canvasRect.Right - 24 && !foundEmpty; x += 36)
                {
                    var at = automation.FromPoint(new System.Drawing.Point(x, y));
                    var id = at?.Properties.AutomationId.ValueOrDefault ?? "";
                    var parentId = at?.Parent?.Properties.AutomationId.ValueOrDefault ?? "";
                    if (!id.StartsWith("node-", StringComparison.Ordinal) && !parentId.StartsWith("node-", StringComparison.Ordinal))
                    {
                        empty = new System.Drawing.Point(x, y);
                        foundEmpty = true;
                    }
                }
            }
            Assert.True(foundEmpty, "an empty point of the canvas to start the pan from");
            var beforePan = Node().BoundingRectangle;
            DragMouse(empty, new System.Drawing.Point(empty.X + 90, empty.Y + 30));
            Retry(() =>
            {
                var now = Node().BoundingRectangle;
                return Math.Abs(now.X - beforePan.X) >= 45 ? window : null;
            }, "the canvas panned by the drag", 15);
            Shot(window, "workflow-panned");
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try { WindowShot.Save(window, Path.Combine(dir, "mimi-ui-workflow-failure.png")); } catch (Exception) { }
            throw;
        }
    }

    [SeededModelDataFact]
    public void The_long_model_list_scrolls_to_its_last_row_and_a_vision_field_offers_only_vision_models()
    {
        var window = Launch();
        try
        {
            SignIn(window);
            var workspace = OpenWorkspace(window);

            // The picker opens fast even with hundreds of models behind it, and proves it is virtualized:
            // the tree holds only the rows on screen, yet the last of them is one scroll journey away.
            var watch = Stopwatch.StartNew();
            Press(ById(workspace, "WorkspaceModel"));
            Retry(() => WithPrefix(workspace, "WorkspaceModel-mock/bulk-").Length > 0 ? workspace : null, "model rows in the picker", 30);
            watch.Stop();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"the picker opened in {watch.Elapsed}");
            Assert.True(WithPrefix(workspace, "WorkspaceModel-mock/bulk-").Length < 100, "only on-screen rows are built");
            Shot(workspace, "model-picker-long");

            var scroller = Retry(() => workspace.FindAllDescendants()
                .FirstOrDefault(view => view.Patterns.Scroll.IsSupported
                    && view.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceModel-mock/bulk-001")) is not null), "the picker scroll viewer", 20);
            AutomationElement? last = null;
            for (var presses = 0; presses < 60 && last is null; presses++)
            {
                last = workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceModel-mock/bulk-299"));
                if (last is not null) break;
                try { scroller.Patterns.Scroll.Pattern.Scroll(FlaUI.Core.Definitions.ScrollAmount.NoAmount, FlaUI.Core.Definitions.ScrollAmount.LargeIncrement); }
                catch (Exception) { break; }
                Thread.Sleep(250);
            }
            Assert.NotNull(last);
            workspace.SetForeground();
            Press(last!);
            Retry(() => TextContaining(workspace, "bulk-299") is not null ? workspace : null, "the last model picked", 15);
            Shot(workspace, "model-picker-picked-last");

            workspace.Close();
            Thread.Sleep(800);
            window.SetForeground();

            // A capability field (the agent's vision reader) offers only models that can take pictures:
            // the vision model is there, the text-only bulk and the image painter are not.
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "ผู้ช่วย");
            var agentRow = Retry(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .FirstOrDefault(button => (button.Properties.AutomationId.ValueOrDefault ?? "") == "agents-row-test"), "the test agent row", 30);
            agentRow.AsButton().Invoke();
            Retry(() => TextContaining(window, "รูปของ agent") is not null ? window : null, "the agent form", 30);
            var vision = Retry(() => window.FindFirstDescendant(cf => cf.ByName("ตัวช่วยอ่านรูป / PDF / วิดีโอ → ข้อความ").And(cf.ByControlType(ControlType.Button))), "the vision model field", 30);
            vision.AsButton().Invoke();
            Thread.Sleep(800);
            var eyes = FindEverywhere(window, "FormModel-mock/eyes", 20);
            Assert.NotNull(eyes);
            var anyTextOnly = app!.GetAllTopLevelWindows(automation).Append(window)
                .SelectMany(top => top.FindAllDescendants(cf => cf.ByAutomationId("FormModel-mock/painter")))
                .FirstOrDefault();
            Assert.Null(anyTextOnly);
            Shot(window, "vision-picker");
            // Searching the filtered list for a filtered-out model says so instead of offering it.
            // The picker's own search box: the agent form under it has text boxes too.
            FindEverywhere(window, "FormModelSearch", 10).AsTextBox().Text = "painter";
            Retry(() => (FindTextEverywhere(window, "ไม่พบโมเดลที่ตรงกับคำค้นหา") ?? FindTextEverywhere(window, "No models match your search.")) is not null ? window : null, "no match in the filtered list", 15);
            Keyboard.Press(VirtualKeyShort.ESCAPE);
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-picker-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-picker-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault}"));
                }
            }
            catch (Exception)
            {
            }
            throw;
        }
    }
}
