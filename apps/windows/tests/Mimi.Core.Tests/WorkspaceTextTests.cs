using System.Text.Json;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>The folder settings and the preview before an agent moves, as the app words them.</summary>
public sealed class WorkspaceTextTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string Preview = """
    {"agent":"mimi","alreadyPrivate":false,"shell":"off","onPc":false,
     "workingFolderNow":"C:\\w","workingFolderAfter":"C:\\w\\mimi-workspaces\\Agents\\mimi","sharedFolder":"C:\\w\\mimi-workspaces\\Shared",
     "lostFolders":["C:\\w"],"lostTools":[{"name":"git_status","reason":"r"}],"blockers":[],
     "files":["a.txt","b/c.txt"],"outside":["D:\\x"],
     "workflows":[{"workflow":"daily","node":"read","path":"a.txt","effect":"moves"},{"workflow":"daily","node":"log","path":"D:\\y","effect":"breaks"}]}
    """;

    [Fact]
    public void The_preview_says_what_changes_before_anything_does()
    {
        var sections = WorkspaceText.Sections(Element(Preview));
        Assert.StartsWith("โฟลเดอร์ทำงาน", sections[0].Heading);
        Assert.Equal(3, sections[0].Lines.Count);
        var all = string.Join("\n", sections.SelectMany(section => section.Lines));
        Assert.Contains("git_status — r", all);
        Assert.Contains("daily › read: a.txt — จะชี้ไปโฟลเดอร์ใหม่", all);
        Assert.Contains("daily › log: D:\\y — จะใช้ไม่ได้", all);
        Assert.Contains("D:\\x", all);
        Assert.Equal(["a.txt", "b/c.txt"], WorkspaceText.Files(Element(Preview)));
        Assert.True(WorkspaceText.CanApply(Element(Preview)));
    }

    [Fact]
    public void A_blocked_or_already_private_agent_cannot_be_applied_and_blockers_come_first()
    {
        var blocked = Element(Preview.Replace("\"blockers\":[]", "\"blockers\":[\"ใช้ CLI runtime\"]"));
        Assert.False(WorkspaceText.CanApply(blocked));
        Assert.Equal("ย้ายไม่ได้ตอนนี้", WorkspaceText.Sections(blocked)[0].Heading);
        Assert.False(WorkspaceText.CanApply(Element(Preview.Replace("\"alreadyPrivate\":false", "\"alreadyPrivate\":true"))));
    }

    [Fact]
    public void Commands_next_to_a_private_folder_are_warned_about_and_nothing_calls_it_a_sandbox()
    {
        foreach (var shell in new[] { "ask", "normal" }) Assert.Contains("โฟลเดอร์ไม่ได้ขัง shell", WorkspaceText.ShellWarning(true, shell));
        Assert.Equal("", WorkspaceText.ShellWarning(true, "off"));
        Assert.Equal("", WorkspaceText.ShellWarning(true, "default"));
        Assert.Equal("", WorkspaceText.ShellWarning(false, "normal"));
        Assert.Contains("ไม่ใช่ sandbox", WorkspaceText.FolderHint);
        Assert.Equal(["default", "off", "ask", "normal"], WorkspaceText.ShellChoices.Select(choice => choice.Value));
    }

    [Fact]
    public void The_frames_carry_only_a_chosen_policy_and_the_ticked_files()
    {
        Assert.Equal("""{"type":"workspace-preview","name":"mimi","sharedFolderRead":false,"folders":[]}""", WorkspaceText.PreviewFrame("mimi", "default", false, []));
        Assert.Equal(
            """{"type":"workspace-migrate","name":"mimi","shell":"ask","sharedFolderRead":true,"folders":[{"path":"C:\\p","access":"write"}],"copy":["a.txt"]}""",
            WorkspaceText.MigrateFrame("mimi", "ask", true, WorkspaceText.Folders("C:\\p", ""), ["a.txt"]));
    }

    [Fact]
    public void Project_folders_are_two_boxes_and_read_only_unless_in_the_write_one()
    {
        var folders = WorkspaceText.Folders(" /a \r\n\r\n/b", "/c");
        Assert.Equal("""[{"path":"/a","access":"write"},{"path":"/b","access":"write"},{"path":"/c","access":"read"}]""", folders.ToJsonString());
        var agent = new System.Text.Json.Nodes.JsonObject { ["folders"] = folders };
        Assert.Equal("/a\n/b", WorkspaceText.FolderLines(agent, "write"));
        Assert.Equal("/c", WorkspaceText.FolderLines(agent, "read"));
        Assert.Equal("", WorkspaceText.FolderLines([], "read"));
    }

    [Fact]
    public void Tools_that_are_off_are_named_and_a_new_agent_is_never_moved_to_all_folders_for_the_user()
    {
        var agent = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"offTools":[{"name":"git_status","reason":"r"},{"name":"run_shell","reason":"r"}]}""")!;
        Assert.EndsWith("git_status, run_shell", WorkspaceText.OffTools(agent));
        Assert.Equal("", WorkspaceText.OffTools([]));
        Assert.Contains("ไม่เปลี่ยนเป็นโฟลเดอร์รวมให้เอง", WorkspaceText.NewAgentHint);
    }

    [Fact]
    public void A_folder_picked_for_a_job_is_added_after_the_first_one_which_is_never_granted_whole()
    {
        IReadOnlyList<string> allowed = [@"C:\Users\a\Mimi\workspace"];
        var (problem, dirs) = WorkspaceText.FolderForAgent(@"D:\Receipts", allowed);
        Assert.Null(problem);
        Assert.Equal([allowed[0], @"D:\Receipts"], dirs);
        Assert.Same(allowed, WorkspaceText.FolderForAgent(allowed[0] + @"\receipts", allowed).AllowedDirs);
        foreach (var whole in new[] { allowed[0], allowed[0].ToUpperInvariant() + @"\", @"C:\Users\a", @"C:\Users\a\Mimi", allowed[0] + @"\mimi-workspaces\Agents\x" })
        {
            Assert.NotNull(WorkspaceText.FolderForAgent(whole, allowed).Problem);
        }
        Assert.Null(WorkspaceText.FolderForAgent(@"C:\Users\a\Mimi\workspace-old", allowed).Problem);
    }

    [Fact]
    public void A_failed_copy_says_the_agent_was_not_moved()
    {
        var failed = WorkspaceText.Result(Element("""{"switched":false,"copied":[],"kept":[],"failed":[{"path":"a.txt","error":"denied"}]}"""));
        Assert.Contains("ยังไม่ได้ย้าย", failed);
        Assert.Contains("a.txt: denied", failed);
        var done = WorkspaceText.Result(Element("""{"switched":true,"copied":["a"],"kept":["b"],"failed":[]}"""));
        Assert.Contains("คัดลอก 1 ไฟล์", done);
        Assert.Contains("ไม่เขียนทับ", done);
    }
}
