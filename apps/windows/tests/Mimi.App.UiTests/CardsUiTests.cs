using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>
/// The cards of a chat and long answers in the Workspace, in the real app. The cards need a test agent with
/// <c>map_search</c> and <c>show_comparison</c> and the internet (the map and the pictures come from open services),
/// so that test runs only with MIMI_UI_TEST_CARDS=1.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private static void SayInChat(Window window, string words)
    {
        Type(ById(window, "Composer", 30), words);
        ById(window, "SendButton").AsButton().Invoke();
    }

    [CoreFact]
    public void The_chat_shows_places_on_a_map_and_products_with_pictures()
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_CARDS") != "1") return;
        var window = Launch();
        SignIn(window);
        OpenTestChat(window);

        SayInChat(window, "#map 7-Eleven | ลาดพร้าว 101");
        Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("PlaceDirections-1")), "the first place", 60);
        Retry(() => TextContaining(window, "ร้านตามแผนที่ด้านบน"), "the answer under the map", 30);
        Thread.Sleep(2500);
        ScreenShot(window, "card-list");
        // The map stands over the list: turn the wheel back up to it.
        FlaUI.Core.Input.Mouse.Position = new System.Drawing.Point(window.BoundingRectangle.X + window.BoundingRectangle.Width / 2, window.BoundingRectangle.Y + window.BoundingRectangle.Height / 2);
        FlaUI.Core.Input.Mouse.Scroll(5);
        Thread.Sleep(900);
        ScreenShot(window, "card-map");
        Assert.NotNull(TextContaining(window, "OpenStreetMap"));

        SayInChat(window, "#compare");
        Retry(() => TextContaining(window, "Nikon ZR"), "the comparison", 60);
        Retry(() => TextContaining(window, "งานวิดีโอเลือก FX30"), "the answer under the comparison", 30);
        Thread.Sleep(2500);
        // Sent from higher up in the chat: the view has gone down to the new answer.
        Assert.False(TextContaining(window, "งานวิดีโอเลือก FX30")!.IsOffscreen, "the chat stayed where it was");
        ScreenShot(window, "card-compare");
        Assert.NotNull(TextContaining(window, "ในงบ"));
        Assert.NotNull(TextContaining(window, "เกินงบ"));
    }

    [CoreFact]
    public void The_workspace_draws_tables_and_a_diff_outside_git_does_not_freeze_it()
    {
        var project = Path.Combine(Path.GetTempPath(), $"mimi-read-{Guid.NewGuid():N}");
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
            // The mock model says the words back, so its answer holds this table.
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "เทียบให้หน่อย\n\n| รุ่น | ราคา |\n|---|---|\n| CR02A | 1,550 บาท |\n\nซื้อที่ไหน ในไทยคนส่วนใหญ่ซื้อผ่านร้านที่รีวิวเยอะ";
            Press(ById(workspace, "WorkspaceSend"));
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceLine-reply")), "the answer", 40);
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null ? workspace : null, "the turn over", 40);
            Thread.Sleep(800);
            ScreenShot(workspace, "ws-reading");
            var reply = ById(workspace, "WorkspaceLine-reply");
            // The cell stands alone: a table drawn as words would hold the bars too.
            Assert.Contains(reply.FindAllDescendants(), element => (element.Properties.Name.ValueOrDefault ?? "").Trim() == "1,550 บาท");

            // The temp folder is no repository. The diff button used to wait for git forever.
            Press(ById(workspace, "WorkspaceChanges"));
            PressTab(workspace, "changes");
            Press(Retry(() => workspace.FindFirstDescendant(cf => cf.ByName("ดู diff").And(cf.ByControlType(ControlType.Button))), "the diff button"));
            Retry(() => TextContaining(workspace, "โฟลเดอร์นี้ไม่ใช่ git repo"), "the reason in words", 15);
            ScreenShot(workspace, "ws-no-git");
            workspace.Close();
        }
        finally
        {
            try { Directory.Delete(project, true); }
            catch (IOException) { }
        }
    }
}
