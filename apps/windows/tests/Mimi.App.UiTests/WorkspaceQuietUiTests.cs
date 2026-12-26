using System.Diagnostics;
using FlaUI.Core.AutomationElements;

namespace Mimi.App.UiTests;

/// <summary>The Workspace leaves the processor alone when nothing happens: before, while and after an answer comes in.</summary>
public sealed partial class SignInChatMusicTests
{
    [CoreFact]
    public void The_workspace_is_quiet_when_nothing_happens()
    {
        var project = Path.Combine(Path.GetTempPath(), $"mimi-quiet-{Guid.NewGuid():N}");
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
            ById(workspace, "WorkspaceNewSession");
            Thread.Sleep(5000);
            var before = Load(30);

            ById(workspace, "WorkspaceComposer").AsTextBox().Text = "#long";
            Press(ById(workspace, "WorkspaceSend"));
            Thread.Sleep(5000);
            var during = Load(15);
            Retry(() => workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceWorking")) is null && workspace.FindFirstDescendant(cf => cf.ByAutomationId("WorkspaceSend"))?.Name == "ส่ง" ? workspace : null, "the turn over", 90);
            Thread.Sleep(5000);
            var after = Load(30);

            var said = $"percent of one processor core: idle {before:0.0}, while an answer streams {during:0.0}, after it {after:0.0}";
            if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS") is { Length: > 0 } dir) File.WriteAllText(Path.Combine(dir, "workspace-load.txt"), said);
            Assert.True(before < 10 && after < 10, said);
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

    /// <summary>What the app itself used over these seconds, as a percentage of one core. Nothing is asked of its windows meanwhile.</summary>
    private double Load(int seconds)
    {
        using var process = Process.GetProcessById(app!.ProcessId);
        var used = process.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        Thread.Sleep(seconds * 1000);
        process.Refresh();
        return (process.TotalProcessorTime - used).TotalMilliseconds / clock.ElapsedMilliseconds * 100;
    }
}
