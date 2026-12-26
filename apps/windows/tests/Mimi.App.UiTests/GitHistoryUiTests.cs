using System.Diagnostics;
using FlaUI.Core.AutomationElements;

namespace Mimi.App.UiTests;

/// <summary>
/// The Workspace's "Git history" tab in the real app, on a small repository made for the test. With
/// MIMI_UI_TEST_HISTORY_FOLDER naming a repository of more than 200 commits, the second part also scrolls it.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private static string HistoryGit(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var arg in new[] { "-c", "user.name=ทดสอบ", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", "-c", "core.autocrlf=false" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(20000), "git did not end");
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {errors.Result}");
        return output.Trim();
    }

    private static void HistoryProject(string folder)
    {
        void Write(string name, string text) => File.WriteAllText(Path.Combine(folder, name), text);
        void Commit(string message)
        {
            HistoryGit(folder, "add", "-A");
            HistoryGit(folder, "commit", "-q", "-m", message);
        }
        Directory.CreateDirectory(folder);
        HistoryGit(folder, "init", "-q", "-b", "main");
        Write("a.txt", "one\n");
        Commit("เริ่มโปรเจกต์");
        HistoryGit(folder, "switch", "-q", "-c", "งาน/ลองสูตรใหม่");
        Write("สูตรอาหาร.txt", "แกงเขียวหวาน\n");
        Commit("เพิ่มสูตรแกงเขียวหวาน พร้อมหมายเหตุยาว ๆ ว่าควรใส่ใบโหระพาตอนสุดท้ายเพื่อให้ยังหอมอยู่");
        HistoryGit(folder, "switch", "-q", "main");
        Write("a.txt", "one\ntwo\n");
        Commit("แก้ a.txt บน main");
        HistoryGit(folder, "merge", "-q", "--no-ff", "-m", "รวมสูตรใหม่เข้า main", "งาน/ลองสูตรใหม่");
        HistoryGit(folder, "tag", "v1.0");
        Write("a.txt", "one\ntwo\nthree\n"); // not committed
        Write("สูตรอาหาร.txt", "แกงเขียวหวาน\nใส่ใบโหระพา\n");
    }

    private Window OpenHistoryWorkspace()
    {
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "Workspace");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);
        return workspace;
    }

    [CoreFact]
    public void The_git_history_tab_shows_the_tree_and_opens_a_commit()
    {
        var project = Path.Combine(Path.GetTempPath(), $"mimi-history-{Guid.NewGuid():N}");
        HistoryProject(project);
        var merge = HistoryGit(project, "rev-parse", "HEAD")[..7];
        workspaceFolder = project;
        try
        {
            // The branch name under the message box opens the tab.
            var workspace = OpenHistoryWorkspace();
            Press(Retry(() => app_find(workspace, "WorkspaceBranch") is { IsOffscreen: false } found ? found : null, "the branch under the message box", 30));
            var row = Retry(() => app_find(workspace, $"WorkspaceHistoryCommit-{merge}"), "the merge commit in the list", 30);
            Assert.Contains("รวมสูตรใหม่เข้า main", row.Name);
            Assert.Contains("main", ById(workspace, "WorkspaceHistoryBranch").Name);
            Retry(() => app_find(workspace, "WorkspaceHistoryUncommitted"), "the row of files not committed");
            ScreenShot(workspace, "history-list");

            // A commit: its message and files; a file: its diff.
            Press(row);
            Retry(() => app_find(workspace, "WorkspaceHistoryMessage"), "the commit's message");
            var file = Retry(() => app_find(workspace, "WorkspaceHistoryFile-สูตรอาหาร.txt"), "the file the merge brought in", 30);
            Press(file);
            Retry(() => app_find(workspace, "WorkspaceHistoryDiff") is { } box && box.AsTextBox().Text.Contains("แกงเขียวหวาน") ? box : null, "the diff of the file", 30);
            ScreenShot(workspace, "history-commit");
            Press(ById(workspace, "WorkspaceHistoryBack"));

            // Only the checked-out branch: the merge is still there.
            Press(ById(workspace, "WorkspaceHistoryScope"));
            Press(Retry(() => app_find(workspace, "WorkspaceHistoryScope-current"), "current branch in the menu"));
            Retry(() => app_find(workspace, $"WorkspaceHistoryCommit-{merge}"), "the merge commit, current branch only", 30);

            // The files not committed open the Changes tab.
            Press(ById(workspace, "WorkspaceHistoryUncommitted"));
            Retry(() => app_find(workspace, "WorkspaceChanged-a.txt"), "a.txt among the changes", 30);
            // A Thai name is a name, not git's \\ooo codes, and each file has its own numbers.
            Retry(() => app_find(workspace, "WorkspaceChanged-สูตรอาหาร.txt"), "the Thai file among the changes", 10);
            Thread.Sleep(800);
            ScreenShot(workspace, "changes-thai");
            workspace.Close();
        }
        finally
        {
            workspaceFolder = null;
            try
            {
                foreach (var file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(project, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // the app may still hold a file of it
            }
        }
    }

    /// <summary>A dark window with a narrow dock, the tab opened from "+"; a big repository is scrolled to its older commits.</summary>
    [CoreFact]
    public void The_git_history_tab_reads_in_a_narrow_dark_dock_and_loads_older_commits()
    {
        if (Environment.GetEnvironmentVariable("MIMI_UI_TEST_HISTORY_FOLDER") is not { Length: > 0 } big) return;
        Directory.CreateDirectory(Path.Combine(home, "Roaming", "Mimi"));
        var config = new System.Text.Json.Nodes.JsonObject
        {
            ["server"] = "",
            ["pcAgent"] = new System.Text.Json.Nodes.JsonObject { ["enabled"] = false, ["autoOn"] = 1 },
            ["windows"] = new System.Text.Json.Nodes.JsonObject
            {
                ["theme"] = "dark",
                ["workspaceRoot"] = big,
                ["workspaceLayout"] = new System.Text.Json.Nodes.JsonObject { ["rightRatio"] = 0.05 },
            },
        };
        File.WriteAllText(Path.Combine(home, "Roaming", "Mimi", "config.json"), config.ToJsonString());
        var start = new ProcessStartInfo(AppExe()) { UseShellExecute = false };
        start.Environment["MIMI_WINDOWS_HOME"] = home;
        app = FlaUI.Core.Application.Launch(start);
        var window = Retry(() => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)), "main window");
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "Workspace");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);

        Press(ById(workspace, "WorkspaceTabAdd"));
        var clock = Stopwatch.StartNew();
        MenuItem(workspace, "ประวัติ git");
        Retry(() => Commits(workspace).FirstOrDefault(), "the first commits", 40);
        var first = clock.Elapsed;
        ScreenShot(workspace, "history-narrow-dark");

        var list = ById(workspace, "WorkspaceHistoryList");
        var scroll = list.Patterns.Scroll.IsSupported ? list : list.Parent;
        var newest = Commits(workspace).First().AutomationId;
        // To the end of the first page, which asks for the next, and then to the end of that.
        for (var i = 0; i < 2; i++)
        {
            scroll.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            Thread.Sleep(2500);
        }
        ScreenShot(workspace, "history-scrolled");
        // The list keeps rows it may use again, off the screen.
        Assert.DoesNotContain(Commits(workspace), row => row.AutomationId == newest && !row.IsOffscreen);
        var note = Environment.GetEnvironmentVariable("MIMI_UI_TEST_SHOTS");
        if (note is { Length: > 0 }) File.WriteAllText(Path.Combine(note, "history-timing.txt"), $"first commits after {first.TotalMilliseconds:0} ms; rows made now: {Commits(workspace).Length}");
        workspace.Close();
    }

    private static AutomationElement[] Commits(Window workspace) =>
        workspace.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
            .Where(button => (button.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("WorkspaceHistoryCommit-", StringComparison.Ordinal))
            .ToArray();
}
