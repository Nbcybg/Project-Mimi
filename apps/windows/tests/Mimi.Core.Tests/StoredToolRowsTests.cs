using System.Text.Json;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>A stored answer's tool rows: a new core sends id, input, ok and output; an old one sends only a summary.</summary>
public class StoredToolRowsTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void A_stored_call_becomes_a_row_that_opens_to_its_input_and_output()
    {
        var rows = ToolRow.RowsOf([
            new ToolSummary("write_file", "Write note.txt", "call-1", true, "written", Element("""{"path":"note.txt","content":"hello"}""")),
            new ToolSummary("run_shell", "Run the tests", "call-2", false, "exit 1", Element("""{"command":"npm test"}""")),
        ]);

        Assert.Equal(2, rows.Count);
        Assert.Equal("write_file", rows[0].Name);
        Assert.Equal("Write note.txt", rows[0].Arg);
        Assert.Equal("call-1", rows[0].Id);
        Assert.True(rows[0].Ok);
        Assert.Equal("written", rows[0].Output);
        Assert.Equal("""{"path":"note.txt","content":"hello"}""", rows[0].Input);
        Assert.False(rows[0].Running);
        Assert.Equal("call-2", rows[1].Id);
        Assert.False(rows[1].Ok);
        Assert.Equal("exit 1", rows[1].Output);
    }

    [Fact]
    public void An_old_core_sends_only_a_summary_so_the_caption_stays()
    {
        var rows = ToolRow.RowsOf([new ToolSummary("read_file", "Read a.txt")]);
        Assert.Empty(rows);

        var item = new MessageItem("m:1", 1, false, "Mimi", "", null, [], "read_file: Read a.txt", "10:00", null);
        Assert.True(item.HasTools);
        Assert.False(item.HasToolRows);
        Assert.True(item.HasToolsCaption);
    }

    [Fact]
    public void A_call_with_no_result_yet_is_a_row_that_says_it_is_still_running()
    {
        var rows = ToolRow.RowsOf([new ToolSummary("write_file", "Write a.txt", "call-9", null, "", Element("""{"path":"a.txt"}"""))]);

        var row = Assert.Single(rows);
        Assert.True(row.Running);
        Assert.Equal("""{"path":"a.txt"}""", row.WholeInput);
    }

    [Fact]
    public void Two_messages_that_differ_only_in_their_tool_rows_are_not_equal()
    {
        var one = new MessageItem("m:1", 1, false, "Mimi", "", null, [], "write_file: a", "10:00", null,
            ToolRows: ToolRow.RowsOf([new ToolSummary("write_file", "a", "call-1", true, "ok")]));
        var two = one with { ToolRows = ToolRow.RowsOf([new ToolSummary("write_file", "a", "call-1", false, "failed")]) };

        Assert.NotEqual(one, two);
        Assert.Equal(one, one with { });
    }
}
