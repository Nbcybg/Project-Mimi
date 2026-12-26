using System.Text.Json;
using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>The turn helper's lines: a reply, a push, and lines that are neither.</summary>
public class TurnUndoTests
{
    private const string FullLine = """
        @@mimi-turns@@{"id":"r1","ok":true,"error":null,"turns":[{"turn":"t1","thread":"code-5","root":"C:\\p","startedAt":"2026-12-24T00:00:00Z","files":[{"path":"C:\\p\\a.txt","name":"a.txt","kind":"modified","from":null,"added":3,"removed":1,"binary":false,"state":"ready","why":null},{"path":"C:\\p\\b.png","name":"b.png","kind":"added","from":null,"added":null,"removed":null,"binary":true,"state":"changed","why":null},{"path":"C:\\p\\c.txt","name":"c.txt","kind":"deleted","from":null,"added":2,"removed":4,"binary":false,"state":"blocked","why":"locked"}],"notes":["background"],"noteDetail":null,"undone":{"at":"2026-12-24T00:01:00Z","backupDir":"C:\\p\\.mimi","interrupted":false},"canUndo":true,"canRedo":false}],"path":null,"diff":null,"truncated":false,"done":["t1"],"skipped":[{"name":"a.txt","why":"changed"}],"locked":["x"],"backupDir":null}
        """;

    [Fact]
    public void A_full_line_becomes_a_reply_with_its_turns()
    {
        var reply = TurnUndo.Parse(FullLine)!;
        Assert.Equal("r1", reply.Id);
        Assert.True(reply.Ok);
        Assert.Null(reply.Error);
        Assert.False(reply.Truncated);
        Assert.Equal(["t1"], reply.Done);
        Assert.Equal(["x"], reply.Locked);
        Assert.Equal([new TurnSkipped("a.txt", "changed")], reply.Skipped);
        var turn = Assert.Single(reply.Turns);
        Assert.Equal(("t1", "code-5", @"C:\p", "2026-12-24T00:00:00Z"), (turn.Turn, turn.Thread, turn.Root, turn.StartedAt));
        Assert.Equal(["background"], turn.Notes);
        Assert.Null(turn.NoteDetail);
        Assert.True(turn.CanUndo);
        Assert.False(turn.CanRedo);
        Assert.Equal(new TurnUndone("2026-12-24T00:01:00Z", @"C:\p\.mimi", false), turn.Undone);
        Assert.Equal(3, turn.Files.Count);
        // The binary file has no counts, so it adds nothing.
        Assert.Equal(5, turn.Added);
        Assert.Equal(5, turn.Removed);
        Assert.Equal(["b.png"], turn.Changed.Select(file => file.Name));
        Assert.Equal(["c.txt"], turn.Blocked.Select(file => file.Name));
        var first = turn.Files[0];
        Assert.Equal((@"C:\p\a.txt", "a.txt", "modified", "ready"), (first.Path, first.Name, first.Kind, first.State));
        Assert.Null(first.From);
        Assert.Equal(3, first.Added);
        Assert.Equal(1, first.Removed);
        Assert.False(first.Binary);
        Assert.Null(first.Why);
        Assert.True(turn.Files[1].Binary);
        Assert.Null(turn.Files[1].Added);
        Assert.Equal("locked", turn.Files[2].Why);
    }

    [Fact]
    public void A_push_has_no_id_and_names_the_turn_that_changed()
    {
        var reply = TurnUndo.Parse("""@@mimi-turns@@{"changed":"t9"}""")!;
        Assert.Equal("", reply.Id);
        Assert.Equal("t9", reply.ChangedTurn);
        Assert.False(reply.Ok);
        Assert.Empty(reply.Turns);
        Assert.Empty(reply.Skipped);
        Assert.Null(reply.Error);
    }

    [Fact]
    public void Lines_that_are_not_turn_objects_are_null()
    {
        Assert.Null(TurnUndo.Parse("hello"));
        Assert.Null(TurnUndo.Parse("@@mimi-consent@@{}"));
        Assert.Null(TurnUndo.Parse("@@mimi-turns@@{broken"));
        Assert.Null(TurnUndo.Parse("@@mimi-turns@@[1,2]"));
        Assert.Null(TurnUndo.Parse("@@mimi-turns@@\"text\""));
        Assert.Null(TurnUndo.Parse("@@mimi-turns@@"));
        Assert.NotNull(TurnUndo.Parse("@@mimi-turns@@{}"));
    }

    [Fact]
    public void Wrong_types_become_empty_values_and_odd_items_are_skipped()
    {
        var reply = TurnUndo.Parse("""
            @@mimi-turns@@{"id":5,"ok":"yes","error":7,"turns":[{"turn":1,"files":[{"added":"3","state":"ready"},null,4],"notes":["a",2],"canUndo":"true"},3],"done":"t1","skipped":[{"name":"a.txt"},null],"locked":[false,"x"],"changed":"t2"}
            """)!;
        Assert.Equal("", reply.Id);
        Assert.False(reply.Ok);
        Assert.Null(reply.Error);
        var turn = Assert.Single(reply.Turns);
        Assert.Equal("", turn.Turn);
        var file = Assert.Single(turn.Files);
        Assert.Equal("", file.Path);
        Assert.Null(file.Added);
        Assert.Equal("ready", file.State);
        Assert.Equal(["a"], turn.Notes);
        Assert.False(turn.CanUndo);
        Assert.Null(turn.Undone);
        Assert.Empty(reply.Done);
        Assert.Equal([new TurnSkipped("a.txt", "")], reply.Skipped);
        Assert.Equal(["x"], reply.Locked);
        Assert.Equal("t2", reply.ChangedTurn);
        Assert.Empty(TurnUndo.Parse("""@@mimi-turns@@{"turns":{}}""")!.Turns);
    }

    [Fact]
    public void A_request_holds_only_the_fields_it_was_given()
    {
        Assert.Equal(
            """{"type":"turn-undo","id":"r2","action":"undo","turn":"t1","turns":["a","b"],"thread":"code-5","path":"C:\\p\\a.txt","force":["a.txt"]}""",
            JsonSerializer.Serialize(TurnUndo.Request("r2", "undo", "t1", ["a", "b"], "code-5", @"C:\p\a.txt", ["a.txt"])));
        Assert.Equal("""{"type":"turn-undo","id":"r3","action":"status"}""", JsonSerializer.Serialize(TurnUndo.Request("r3", "status")));
    }
}

/// <summary>PerFile reads <c>git diff --numstat -z</c>.</summary>
public class GitChangesPerFileTests
{
    [Fact]
    public void Modified_files_keep_their_counts_and_are_found_without_case()
    {
        var counts = GitChanges.PerFile("3\t1\tsrc/App.cs\0");
        Assert.Equal(new FileCounts(3, 1), counts["src/App.cs"]);
        Assert.Equal(new FileCounts(3, 1), counts["SRC/APP.CS"]);
        Assert.False(counts.ContainsKey("other.cs"));
    }

    [Fact]
    public void A_rename_is_keyed_by_its_new_path()
    {
        var counts = GitChanges.PerFile("2\t0\t\0old/name.txt\0new/name.txt\0");
        Assert.Equal(new FileCounts(2, 0), counts["new/name.txt"]);
        Assert.False(counts.ContainsKey("old/name.txt"));
    }

    [Fact]
    public void A_rename_does_not_hide_the_records_after_it()
    {
        var counts = GitChanges.PerFile("1\t0\t\0a.txt\0b.txt\0" + "2\t3\tc.txt\0");
        Assert.Equal(new FileCounts(1, 0), counts["b.txt"]);
        Assert.Equal(new FileCounts(2, 3), counts["c.txt"]);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public void A_binary_file_has_no_counts()
    {
        var counts = GitChanges.PerFile("-\t-\timage.png\0");
        Assert.Equal(new FileCounts(null, null), counts["image.png"]);
    }

    [Fact]
    public void Thai_names_and_spaces_are_kept_whole()
    {
        var counts = GitChanges.PerFile("5\t2\tโฟลเดอร์ ไฟล์/รูป ภาพ.png\0" + "1\t1\twith space/a b.txt\0");
        Assert.Equal(new FileCounts(5, 2), counts["โฟลเดอร์ ไฟล์/รูป ภาพ.png"]);
        Assert.Equal(new FileCounts(1, 1), counts["with space/a b.txt"]);
    }

    [Fact]
    public void Backslashes_become_slashes()
    {
        var counts = GitChanges.PerFile("1\t2\tdir\\file.txt\0");
        Assert.Equal(new FileCounts(1, 2), counts["dir/file.txt"]);
    }

    [Fact]
    public void An_empty_output_has_no_files() => Assert.Empty(GitChanges.PerFile(""));
}
