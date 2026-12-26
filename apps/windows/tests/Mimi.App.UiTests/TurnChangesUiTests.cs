using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;

namespace Mimi.App.UiTests;

/// <summary>
/// The box under an answer that changed files, with undo and redo, through the real PC agent. Needs the test core
/// with tests/tools/mock-llm.cjs, its ALLOWED_DIRS holding the folder below: a subfolder of the real home folder
/// (MIMI_UI_TEST_TURNS_DIR, else ~/mimi-turns-ui), which this test makes and deletes.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    /// <summary>The first allowed folder of a computer holds the agents' own folders, so it is never the project itself.</summary>
    private Window LaunchWithPc(string folder, string project)
    {
        Directory.CreateDirectory(Path.Combine(home, "Roaming", "Mimi"));
        var config = new System.Text.Json.Nodes.JsonObject
        {
            ["server"] = "",
            ["pcAgent"] = new System.Text.Json.Nodes.JsonObject { ["enabled"] = true, ["autoOn"] = 1, ["shell"] = false, ["folders"] = new System.Text.Json.Nodes.JsonArray(folder) },
            ["windows"] = new System.Text.Json.Nodes.JsonObject { ["workspaceRoot"] = project },
        };
        File.WriteAllText(Path.Combine(home, "Roaming", "Mimi", "config.json"), Looks(config).ToJsonString());
        var start = new ProcessStartInfo(AppExe()) { UseShellExecute = false };
        start.Environment["MIMI_WINDOWS_HOME"] = home;
        if (Environment.GetEnvironmentVariable("MIMI_DEBUG_LOG") is { Length: > 0 } log) start.Environment["MIMI_DEBUG_LOG"] = log;
        app = Application.Launch(start);
        return Retry(() => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)), "main window");
    }

    [CoreFact]
    public void A_turn_that_wrote_a_file_can_be_undone_and_redone()
    {
        var folder = Environment.GetEnvironmentVariable("MIMI_UI_TEST_TURNS_DIR") is { Length: > 0 } given
            ? given
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "mimi-turns-ui");
        // Never a folder with something in it: the test deletes it at the end.
        Assert.False(Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(), $"{folder} is not empty");
        var project = Path.Combine(folder, "project");
        Directory.CreateDirectory(project);
        var note = Path.Combine(project, "note.txt");
        var window = LaunchWithPc(folder, project);
        try
        {
            SignIn(window);
            WaitPcOnline(window);
            ById(window, "MoreButton").AsButton().Invoke();
            MenuItem(window, "Workspace");
            var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
            workspace.SetForeground();
            LeaveHome(workspace);
            Press(ById(workspace, "WorkspaceNewSession"));
            Press(ById(workspace, "WorkspaceMode"));
            Press(Retry(() => app_find(workspace, "WorkspaceMode-auto"), "the Auto mode"));
            Thread.Sleep(400);
            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "#write-file ทำไฟล์โน้ต";
            Press(ById(workspace, "WorkspaceSend"));
            // The PC agent asks on its own, whatever the session's mode.
            PressConsent(ConsentBox(), yes: true);
            Retry(() => File.Exists(note) ? window : null, "the file written", 40);

            var box = Retry(() => WithPrefix(workspace, "WorkspaceTurnBox-").FirstOrDefault(), "the box of changed files", 40);
            Assert.Contains("1", box.Name, StringComparison.Ordinal);
            workspace.SetForeground();
            Press(box);
            Press(Retry(() => app_find(workspace, "WorkspaceTurnFile-note.txt"), "the file's row"));
            Retry(() => app_find(workspace, "WorkspaceTurnDiff") is { } diff && diff.Patterns.Value.Pattern.Value.Value.Contains("+hello", StringComparison.Ordinal) ? diff : null, "its diff in the Changes tab");
            ScreenShot(workspace, "turn-box");

            Press(Retry(() => WithPrefix(workspace, "WorkspaceTurnUndo-").FirstOrDefault(button => button.IsEnabled), "undo"));
            Retry(() => !File.Exists(note) ? window : null, "the new file taken away again", 30);
            var redo = Retry(() => WithPrefix(workspace, "WorkspaceTurnRedo-").FirstOrDefault(button => button.IsEnabled), "redo", 30);
            ScreenShot(workspace, "turn-undone");
            Press(redo);
            Retry(() => File.Exists(note) ? window : null, "the file back", 30);
            Assert.Equal("hello", File.ReadAllText(note));

            // Changed by hand since: undo names it and, unless told otherwise, leaves it.
            File.WriteAllText(note, "mine");
            Press(Retry(() => WithPrefix(workspace, "WorkspaceTurnUndo-").FirstOrDefault(button => button.IsEnabled), "undo again", 30));
            Retry(() => TextContaining(workspace, "note.txt"), "the question that names the file");
            ScreenShot(workspace, "turn-conflict");
            Press(Retry(() => app_find(workspace, "PrimaryButton"), "the default: leave it", 30));
            Thread.Sleep(2000);
            Assert.Equal("mine", File.ReadAllText(note));
            ScreenShot(workspace, "turn-kept");

            // Another session and back: the box is still there. Clearing takes the records away, not the file.
            var row = WithPrefix(workspace, "WorkspaceSession-").First().AutomationId;
            Press(ById(workspace, "WorkspaceNewSession"));
            Retry(() => WithPrefix(workspace, "WorkspaceTurnBox-").Length == 0 ? workspace : null, "an empty session");
            Press(ById(workspace, row));
            var again = Retry(() => WithPrefix(workspace, "WorkspaceTurnBox-").FirstOrDefault(), "the box after opening the session again", 30);
            if (WithPrefix(workspace, "WorkspaceTurnClear-").Length == 0) Press(again);
            var clear = Retry(() => WithPrefix(workspace, "WorkspaceTurnClear-").FirstOrDefault(button => button.IsEnabled), "clear");
            ScreenShot(workspace, "turn-reopened");
            Press(clear);
            Press(Retry(() => app_find(workspace, "PrimaryButton"), "the question before clearing", 30));
            Retry(() => WithPrefix(workspace, "WorkspaceTurnUndo-").Length == 0 ? workspace : null, "nothing left to undo", 30);
            Assert.Equal("mine", File.ReadAllText(note));
            ScreenShot(workspace, "turn-cleared");
            workspace.Close();
        }
        catch (Exception)
        {
            Qa5Dump(window, "turns-failure");
            throw;
        }
        finally
        {
            try
            {
                app?.Close();
                Directory.Delete(folder, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
