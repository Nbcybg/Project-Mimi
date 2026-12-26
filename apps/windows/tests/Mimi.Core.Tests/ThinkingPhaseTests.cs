using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>
/// The thinking line of a reply comes from the chat's real state, and it names the chat's own agent,
/// never the app's name (the owner saw "Mimi" while another agent was looking at a picture).
/// </summary>
public class ThinkingPhaseTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Names as the session shows them: "eva" is "Eva", the default agent "mimi" is "Mimi".</summary>
    private static string Shown(string id) => id.Length == 0 ? "" : char.ToUpperInvariant(id[0]) + id[1..];

    private static ChatTimeline Chat(string kind = "direct", params string[] agents) =>
        new(1, Chat: new ChatView(1, kind, Agents: agents), Loaded: true);

    private static ThinkingPhase Of(ChatTimeline timeline) => ThinkingPhase.Of(timeline, Shown, Now);

    [Fact]
    public void Looking_at_a_picture_names_the_chats_agent_not_the_app()
    {
        var phase = Of(Chat("direct", "eva") with { Busy = true, Viewing = true });
        Assert.Equal(ThinkingStage.Looking, phase.Stage);
        Assert.Equal("Eva กำลังดูรูป…", phase.Text);
        Assert.True(phase.Waiting);
    }

    [Fact]
    public void A_group_chat_takes_the_agent_that_answered_last_and_never_guesses_one()
    {
        var group = Chat("group", "eva", "kai") with { Busy = true, Viewing = true };
        Assert.Equal("AI กำลังดูรูป…", Of(group).Text);
        var answered = group with { Messages = [new ChatMessageView(1, "user", Text: "hi"), new ChatMessageView(2, "assistant", Agent: "kai", Text: "yo")] };
        Assert.Equal("Kai กำลังดูรูป…", Of(answered).Text);
    }

    [Fact]
    public void The_agent_answering_now_wins()
    {
        var timeline = Chat("group", "eva", "kai") with { Busy = true, Live = new LiveBubble("kai") };
        Assert.Equal("Kai", ThinkingPhase.AgentOf(timeline) is var id ? Shown(id) : "");
    }

    [Fact]
    public void An_answer_with_no_word_yet_still_shows_it_is_waiting()
    {
        // Before: the ring went away and the line was empty until the first word (7-12 s on a slow net).
        var phase = Of(Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva") });
        Assert.Equal(ThinkingStage.Thinking, phase.Stage);
        Assert.Equal("Eva กำลังคิด…", phase.Text);
        Assert.True(phase.Waiting);
    }

    [Fact]
    public void Thinking_counts_from_when_it_really_began_and_ends_with_a_summary()
    {
        var thinking = new LiveThinking("hmm", Now.AddSeconds(-12));
        var running = Of(Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva", [], Thinking: thinking) });
        Assert.Equal("Eva กำลังคิด… 12 วิ", running.Text);
        Assert.True(running.Waiting);

        var tool = new LiveSegment.Tool("k1", "web_search", "x", "read", true);
        var done = Of(Chat("direct", "eva") with
        {
            Busy = true,
            Live = new LiveBubble("eva", [tool, new LiveSegment.Text("ok")], Thinking: thinking with { EndedAt = Now.AddSeconds(-2) }),
        });
        Assert.Equal(ThinkingStage.Done, done.Stage);
        Assert.False(done.Waiting);
        Assert.Equal("คิดไป 10 วิ · 1 ขั้นตอน", done.Text);
    }

    [Fact]
    public void A_tool_being_written_says_which()
    {
        var search = Of(Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva", [], WritingTool: "web_search") });
        Assert.Equal(ThinkingStage.Tool, search.Stage);
        Assert.Equal("กำลังค้นเว็บ…", search.Text);
        var other = Of(Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva", [], WritingTool: "write_file") });
        Assert.Equal("กำลังเตรียม write_file…", other.Text);
    }

    [Fact]
    public void Words_streaming_with_no_thinking_need_no_line()
    {
        var answering = Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva", [new LiveSegment.Text("สวัสดี")]) };
        // A message waiting in the queue does not make the answer say "sending".
        Assert.Equal(ThinkingStage.None, Of(answering.AddPending(new PendingMessage("c1", "ข้อต่อไป", [], Queued: true))).Stage);
        var phase = Of(answering);
        Assert.True(phase.IsNone);
        Assert.False(phase.Waiting);
    }

    [Fact]
    public void The_same_state_and_clock_give_the_same_words()
    {
        var timeline = Chat("direct", "eva") with { Busy = true, Live = new LiveBubble("eva", [], Thinking: new LiveThinking("", Now.AddSeconds(-3))) };
        Assert.Equal(Of(timeline), Of(timeline));
    }
}
