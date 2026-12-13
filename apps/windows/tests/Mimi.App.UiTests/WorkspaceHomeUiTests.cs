using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>The Workspace's home page, the composer's send keys (queue, fork and send) and a session's added folders.</summary>
public sealed partial class SignInChatMusicTests
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    /// <summary>The home page shows once the session list arrives, when the core has sessions: tests of the zones leave it.</summary>
    private static void LeaveHome(Window workspace)
    {
        for (var i = 0; i < 15; i++)
        {
            if (workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceHomeNew")) is { } add)
            {
                Press(add);
                ById(workspace, "WorkspaceComposer");
                return;
            }
            Thread.Sleep(200);
        }
    }

    /// <summary>Real key presses, only into this window: another window in front stops the test instead of being typed into.</summary>
    private static void Keys(Window workspace, params VirtualKeyShort[] keys)
    {
        ById(workspace, "WorkspaceComposer").Focus();
        Thread.Sleep(250);
        Assert.True(GetForegroundWindow() == workspace.Properties.NativeWindowHandle.Value, "the Workspace must be in front for key presses");
        Keyboard.TypeSimultaneously(keys);
        Thread.Sleep(400);
    }

    [CoreFact]
    public void The_home_page_lists_sessions_and_the_composer_keys_queue_and_fork()
    {
        var name = $"mimi-home-{Guid.NewGuid().ToString("N")[..6]}";
        var project = Path.Combine(Path.GetTempPath(), name);
        var extra = Path.Combine(Path.GetTempPath(), $"{name}-lib");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(extra);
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

            void TurnOver() => Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the turn over", 30);
            void Say(string words)
            {
                ById(workspace, "WorkspaceComposer").AsTextBox().Text = words;
                Press(ById(workspace, "WorkspaceSend"));
            }
            foreach (var words in new[] { "ตรวจปุ่มชำระเงิน", "เขียนคู่มือผู้ใช้" })
            {
                Press(ById(workspace, "WorkspaceNewSession"));
                Say(words);
                Retry(() => TextContaining(workspace, "นี่คือคำตอบทดสอบจาก"), "the streamed answer", 40);
                TurnOver();
            }

            // Home: the project's sessions by day, and none of the zones.
            Press(ById(workspace, "WorkspaceHome"));
            ById(workspace, "WorkspaceHomeSearch");
            int Rows() => WithPrefix(workspace, "WorkspaceHomeSession-").Length;
            Retry(() => Rows() == 2 ? workspace : null, "the two sessions of this project");
            ById(workspace, $"WorkspaceHomeProject-{name}");
            Retry(() => TextContaining(workspace, "วันนี้"), "the heading of today");
            Assert.Empty(WithPrefix(workspace, "WorkspaceComposer"));
            ScreenShot(workspace, "ws-home");
            ById(workspace, "WorkspaceHomeSearch").AsTextBox().Text = "คู่มือ";
            Retry(() => Rows() == 1 ? workspace : null, "one row after searching");
            ById(workspace, "WorkspaceHomeSearch").AsTextBox().Text = "";
            Retry(() => Rows() == 2 ? workspace : null, "both rows again");

            // A session whose turn is held at a permission card, so that what is sent now has to wait.
            Press(ById(workspace, "WorkspaceHomeNew"));
            Press(ById(workspace, "WorkspaceMode"));
            Press(Retry(() => app_find(workspace, "WorkspaceMode-manual"), "the Manual mode"));
            Thread.Sleep(400);
            Say("#write-file ทำไฟล์โน้ต");
            AutomationElement? Allow() => workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspacePermAllow-", StringComparison.Ordinal));
            Retry(Allow, "the permission card", 40);

            int Queued() => WithPrefix(workspace, "WorkspaceQueueRemove-").Length;
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "ข้อสอง ด้วย Ctrl+Enter";
            workspace.SetForeground();
            Keys(workspace, VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            Retry(() => Queued() == 1 ? workspace : null, "Ctrl+Enter queues");
            Assert.Equal("", ById(workspace, "WorkspaceComposer").AsTextBox().Text);
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "ข้อสาม ด้วย Enter";
            Keys(workspace, VirtualKeyShort.ENTER);
            Retry(() => Queued() == 2 ? workspace : null, "Enter queues too");
            ScreenShot(workspace, "ws-queue");

            // Ctrl+Alt+Enter: a copy of the session gets the words; the first one goes on waiting with its queue.
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "แยกไปทำอีกทาง";
            Keys(workspace, VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.ENTER);
            Retry(() => Queued() == 0 && Allow() is null && TextContaining(workspace, "แยกไปทำอีกทาง") is not null ? workspace : null, "the fork open with the words", 40);
            Retry(() => TextContaining(workspace, "นี่คือคำตอบทดสอบจาก"), "the fork's answer", 40);
            TurnOver();
            ScreenShot(workspace, "ws-fork");

            // Added folders, through the system's folder picker.
            Press(ById(workspace, "WorkspaceExtraFolders"));
            Press(Retry(() => app_find(workspace, "WorkspaceExtraAdd"), "the add-a-folder row"));
            var picker = Retry(() => workspace.ModalWindows.FirstOrDefault() ?? app!.GetAllTopLevelWindows(automation).SelectMany(top => top.ModalWindows).FirstOrDefault(), "the folder picker", 30);
            var box = Retry(() => picker.FindFirstDescendant(cf => cf.ByAutomationId("1152")), "the folder name box");
            box.Patterns.Value.Pattern.SetValue(extra);
            Press(Retry(() => picker.FindFirstChild(cf => cf.ByAutomationId("1")), "the Select Folder button"));
            Retry(() => TextContaining(workspace, "โฟลเดอร์เสริม 1"), "one added folder", 30);
            Press(ById(workspace, "WorkspaceExtraFolders"));
            Retry(() => app_find(workspace, "WorkspaceExtraRemove-0"), "the folder listed with its remove button");
            ScreenShot(workspace, "ws-extra-folders");
            Keyboard.Press(VirtualKeyShort.ESCAPE);

            Press(ById(workspace, "WorkspaceHome"));
            Retry(() => Rows() == 4 ? workspace : null, "all four sessions at home");
            ScreenShot(workspace, "ws-home-after");
            workspace.Close();
        }
        catch (Exception)
        {
            var dir = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } shots ? shots : Path.GetTempPath();
            try
            {
                foreach (var (top, index) in app!.GetAllTopLevelWindows(automation).Select((top, index) => (top, index)))
                {
                    WindowShot.Save(top, Path.Combine(dir, $"mimi-ui-home-failure-{index}.png"));
                    File.WriteAllLines(Path.Combine(dir, $"mimi-ui-home-failure-{index}.txt"),
                        top.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} id={element.Properties.AutomationId.ValueOrDefault} name={element.Properties.Name.ValueOrDefault} offscreen={element.Properties.IsOffscreen.ValueOrDefault} rect={element.Properties.BoundingRectangle.ValueOrDefault}")
                            .Prepend($"window rect={top.BoundingRectangle}"));
                }
            }
            catch (Exception)
            {
            }
            throw;
        }
        finally
        {
            foreach (var folder in new[] { project, extra })
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
