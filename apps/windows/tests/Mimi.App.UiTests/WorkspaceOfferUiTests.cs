using FlaUI.Core.AutomationElements;

namespace Mimi.App.UiTests;

/// <summary>
/// The "do it in the Workspace" button under an answer that holds a whole page: it opens the Workspace with the
/// request in its message box, unsent. It needs the mock LLM (apps/windows/tests/tools/mock-llm.cjs), which says
/// the person's words back, so the answer holds the page they sent.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void An_answer_with_a_page_offers_the_workspace_and_the_request_waits_unsent_in_its_box()
    {
        var project = Path.Combine(Path.GetTempPath(), $"mimi-offer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(project);
        workspaceFolder = project;
        var window = Launch();
        try
        {
            SignIn(window);
            OpenTestChat(window);
            // The mock model says the words back (the first 200 characters), so the answer holds this page as a code block.
            const string page = "<!doctype html>\n<html>\n<body>\n<h1>เกม</h1>\n<button>เล่น</button>\n</html>";
            var request = $"ทำเกมให้หน่อย\n```html\n{page}\n```";
            SayInChat(window, request);

            // The offer is only on a stored answer, so finding it means the turn is over.
            Press(Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("DoInWorkspace")), "the Workspace offer", 60));

            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            var box = ById(workspace, "WorkspaceComposer", 30).AsTextBox();
            Retry(() => box.Text.Contains("ทำเกมให้หน่อย", StringComparison.Ordinal) && box.Text.Contains("<!doctype html", StringComparison.Ordinal) ? workspace : null, "the request in the message box", 30);
            // Nothing was sent: no answer line, and the words are still in the box.
            Thread.Sleep(800);
            Assert.Null(workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceLine-reply")));
            Assert.Contains("<!doctype html", box.Text);
            Shot(workspace, "workspace-offer");
            workspace.Close();
        }
        finally
        {
            try { Directory.Delete(project, true); }
            catch (IOException) { }
        }
    }
}
