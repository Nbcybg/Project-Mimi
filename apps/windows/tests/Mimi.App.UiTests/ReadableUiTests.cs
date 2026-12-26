using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>What a new person meets first: the connect page, an answer with code, a failure, a permission and a page the agent made.</summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void The_chat_shows_code_links_and_failures_a_person_can_use()
    {
        var window = Launch();
        // Offered on a computer that can run Mimi itself. Never pressed here: it would start the real one.
        Shot(window, "read-connect");
        Assert.NotNull(Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("LocalServerButton")), "the button that uses this computer"));
        SignIn(window);
        OpenTestChat(window);

        SayInChat(window, "#code");
        Retry(() => TextContaining(window, "บรรทัดที่ 24"), "the whole answer", 60);
        Thread.Sleep(1500);
        // Up to the code block, then the wheel over it still moves the chat. The wheel goes to the window under the pointer.
        window.SetForeground();
        Mouse.Position = new System.Drawing.Point(window.BoundingRectangle.X + window.BoundingRectangle.Width / 2, window.BoundingRectangle.Y + window.BoundingRectangle.Height / 2);
        AutomationElement? Code() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).LastOrDefault(text => (text.Properties.Name.ValueOrDefault ?? "").StartsWith("for row in range", StringComparison.Ordinal) && !text.IsOffscreen);
        for (var i = 0; i < 20 && Code() is null; i++)
        {
            Mouse.Scroll(2);
            Thread.Sleep(250);
        }
        Mouse.Scroll(2);
        Thread.Sleep(600);
        Shot(window, "read-code");
        Assert.True(Code() is not null, "the wheel did not bring the code block on screen");
        Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("เอกสาร Python").And(cf.ByControlType(ControlType.Hyperlink))));
        var code = Code()!.BoundingRectangle;
        Mouse.Position = new System.Drawing.Point(code.X + 60, code.Y + code.Height / 2);
        Wheel(-2); // down: the block is near the top, where there is no more to scroll up
        Thread.Sleep(600);
        Assert.NotEqual(code.Y, (Code()?.BoundingRectangle.Y ?? 0));
        Wheel(2); // back, out from under the header
        Thread.Sleep(600);

        // Code can be selected with the mouse, and the button takes the whole block.
        var clipboardBefore = GetClipboard();
        try
        {
            window.SetForeground();
            Retry(() => Code(), "the code block on screen", 5);
            var lines = Code()!.BoundingRectangle;
            SetClipboard("sentinel-not-copied");
            DragMouse(new System.Drawing.Point(lines.X + 2, lines.Y + 6), new System.Drawing.Point(lines.X + 90, lines.Y + 6));
            Assert.True(GetForegroundWindow() == window.Properties.NativeWindowHandle.Value, "the chat must be in front for key presses");
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_C);
            Thread.Sleep(500);
            ScreenShot(window, "read-code-selected");
            Assert.StartsWith("for", GetClipboard());
            Press(Retry(() => window.FindAllDescendants(cf => cf.ByName("คัดลอกโค้ด").And(cf.ByControlType(ControlType.Button))).FirstOrDefault(button => !button.IsOffscreen), "the copy button of the block"));
            Thread.Sleep(500);
            Assert.Contains("print(\"a line of code", GetClipboard());
        }
        finally
        {
            SetClipboard(clipboardBefore);
        }

        SayInChat(window, "#refuse");
        Retry(() => TextContaining(window, "ผู้ให้บริการไม่รับ API key นี้"), "the reason in words", 60);
        Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("TryAgainButton")), "the button to try again", 20);
        Shot(window, "read-failure");
    }

    [CoreFact]
    public void The_workspace_shows_a_made_page_what_was_sent_and_why_it_failed()
    {
        var project = Path.Combine(Path.GetTempPath(), $"mimi-page-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "Workspace");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);
            void Say(string words)
            {
                ById(workspace, "WorkspaceComposer").AsTextBox().Text = words;
                Press(ById(workspace, "WorkspaceSend"));
            }
            AutomationElement? Starts(string id) => workspace.FindAllDescendants().FirstOrDefault(element => (element.Properties.AutomationId.ValueOrDefault ?? "").StartsWith(id, StringComparison.Ordinal));
            void Settle() => Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null ? workspace : null, "the turn over", 40);

            Say("#write-page ทำเกม");
            // A new session may write in its folder without asking; one that asks shows the card in words.
            Retry(() => Starts("WorkspacePermAllow-") ?? Starts("WorkspaceViewWritten"), "the question or the page", 60);
            if (Starts("WorkspacePermAllow-") is { } allow)
            {
                Assert.NotNull(TextContaining(workspace, "ขอเขียนหรือแก้ไฟล์"));
                Shot(workspace, "read-ws-permission");
                Press(allow);
            }
            var view = Retry(() => Starts("WorkspaceViewWritten"), "the button that shows the page", 40);
            Settle();
            Shot(workspace, "read-ws-written");
            Press(view);
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("PLAY ME")), "the page in the Browser tab", 40);
            Shot(workspace, "read-ws-page");

            // Not one of the tabs open to begin with: it comes from the "+".
            Press(ById(workspace, "WorkspaceTabAdd"));
            MenuItem(workspace, "การใช้งาน");
            Press(Retry(() => Starts("WorkspaceRawOpen"), "the button of the raw context"));
            Retry(() => Starts("WorkspaceRaw-messages-"), "what was sent to the model", 30);
            Shot(workspace, "read-ws-raw");
            Press(ById(workspace, "WorkspaceRawBack"));

            PressTab(workspace, "files");
            var file = Retry(() => workspace.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem)).FirstOrDefault(item => (item.Properties.Name.ValueOrDefault ?? "").StartsWith("game.html", StringComparison.Ordinal)), "the file in the tree");
            file.RightClick();
            Retry(() => app!.GetAllTopLevelWindows(automation).Select(top => top.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceTreeMenu-view"))).FirstOrDefault(found => found is not null), "the file's menu");
            Shot(workspace, "read-ws-file-menu");
            Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            file.Click();
            Retry(() => Starts("WorkspaceViewPage"), "the button of the opened file");
            Shot(workspace, "read-ws-file");
            Assert.Null(TextContaining(workspace, "แก้แล้ว"));

            Say("#refuse");
            Retry(() => TextContaining(workspace, "ผู้ให้บริการไม่รับ API key นี้"), "the reason in words", 60);
            Retry(() => Starts("WorkspaceTryAgain"), "the button to try again", 20);
            Shot(workspace, "read-ws-failure");
            workspace.Close();
        }
        finally
        {
            try { Directory.Delete(project, true); }
            catch (IOException) { }
        }
    }
}
