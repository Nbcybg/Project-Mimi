using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Xunit;

namespace Mimi.Core.Tests;

public class TurnEndTests
{
    private static ChatMessageView Said(long id, string role, string text, string? turn) => new(id, role, Text: text, TraceId: turn);

    [Fact]
    public void A_turn_that_changed_files_ends_with_its_marker()
    {
        var timeline = new CodeTimeline(1, Messages: [Said(1, "user", "a", "t1"), Said(2, "assistant", "one", "t1"), Said(3, "assistant", "two", "t1"), Said(4, "user", "b", "t2"), Said(5, "assistant", "three", "t2")]);
        var lines = timeline.Lines(turn => turn == "t1");
        Assert.Equal(new CodeLine.TurnEnd("t1"), lines[3]);
        Assert.Single(lines.OfType<CodeLine.TurnEnd>());
        Assert.Empty(timeline.Lines().OfType<CodeLine.TurnEnd>());
    }

    [Fact]
    public async Task The_client_hands_each_reply_to_the_one_who_asked()
    {
        TurnUndoClient? client = null;
        var changed = new List<string>();
        client = new TurnUndoClient(_ =>
        {
            client!.Received(TurnUndo.Parse("@@mimi-turns@@{\"ok\":true,\"changed\":\"t9\"}")!);
            client.Received(TurnUndo.Parse("@@mimi-turns@@{\"id\":\"turn-1\",\"ok\":true}")!);
            return true;
        });
        client.Changed += changed.Add;
        Assert.True((await client.Ask("list", turns: ["t9"])).Ok);
        Assert.Equal(["t9"], changed);
        Assert.Equal("off", (await new TurnUndoClient(_ => false).Ask("list")).Error);
        Assert.Equal("timeout", (await new TurnUndoClient(_ => true, TimeSpan.FromMilliseconds(20)).Ask("list")).Error);
    }

    [Fact]
    public void A_new_file_is_counted_as_git_would()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "a\r\nb\r\nc");
            Assert.Equal(new FileCounts(3, 0), GitChanges.NewFile(path));
            File.WriteAllBytes(path, [1, 0, 2]);
            Assert.Equal(new FileCounts(null, null), GitChanges.NewFile(path));
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Null(GitChanges.NewFile(path));
    }
}
