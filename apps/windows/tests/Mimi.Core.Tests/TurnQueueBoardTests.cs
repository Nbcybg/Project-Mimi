using System.Text.Json;
using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>The server's turn queue as the chat screen reads it (the core's <c>queue</c> frame).</summary>
public sealed class TurnQueueBoardTests
{
    private static JsonElement Queue(params string[] items) => JsonDocument.Parse($$"""{"type":"queue","items":[{{string.Join(",", items)}}]}""").RootElement.Clone();

    private static string Row(long id, string status, string text = "hi", bool sent = false, long chat = 1, string? client = null) =>
        $$"""{"id":{{id}},"chatId":{{chat}},"status":"{{status}}","text":"{{text}}","attachments":0,"sent":{{(sent ? "true" : "false")}}{{(client is null ? "" : $",\"clientId\":\"{client}\"")}},"createdAt":"2026-12-01T00:00:00Z"}""";

    [Fact]
    public void The_bar_shows_only_what_is_waiting_or_stopped_in_this_chat()
    {
        var board = new TurnQueueBoard();
        board.Apply(Queue(Row(1, "running", sent: true)));
        Assert.Equal(QueueSummary.None, board.Summary(1));

        board.Apply(Queue(Row(1, "running", sent: true), Row(2, "waiting"), Row(3, "waiting"), Row(4, "held", chat: 2)));
        var waiting = board.Summary(1);
        Assert.Equal("รอคิว 2 ข้อความ", waiting.Text);
        Assert.True(waiting.CanPause);
        Assert.False(waiting.CanResume);

        var held = board.Summary(2);
        Assert.Equal("ค้างในคิว 1 ข้อความ", held.Text);
        Assert.False(held.CanPause);
        Assert.True(held.CanResume);
        Assert.False(held.ResendsShown);
    }

    [Fact]
    public void An_interrupted_message_that_already_shows_is_said_so_before_it_is_sent_again()
    {
        var board = new TurnQueueBoard();
        board.Apply(Queue(Row(1, "interrupted", sent: true), Row(2, "held")));
        var summary = board.Summary(1);
        Assert.Contains("ถูกขัดจังหวะ", summary.Text);
        Assert.True(summary.ResendsShown);
        Assert.Equal(["ถูกขัดจังหวะ", "ค้างจากก่อนเซิร์ฟเวอร์ปิด"], board.For(1).Select(item => item.StatusLabel));
    }

    [Fact]
    public void Only_messages_dropped_before_reaching_the_chat_are_reported()
    {
        var board = new TurnQueueBoard();
        board.Apply(Queue(Row(1, "running", client: "a"), Row(2, "waiting", client: "b"), Row(3, "paused", client: "c"), Row(4, "interrupted", sent: true, client: "d")));
        // 1 ended while running (its error, if any, has its own frame), 4 already shows: neither is "dropped".
        var dropped = board.Apply(Queue());
        Assert.Equal(["b", "c"], dropped.Select(item => item.ClientId!));
    }

    [Fact]
    public void A_dropped_message_loses_its_bubble_but_a_refused_one_keeps_its_words()
    {
        var timeline = new ChatTimeline(1)
            .AddPending(new PendingMessage("b", "two", []))
            .AddPending(new PendingMessage("c", "three", [], Failed: "no"));
        var after = timeline.DropPending(new HashSet<string> { "b", "c" });
        Assert.Equal(["c"], after.PendingList.Select(item => item.ClientId));
        Assert.Same(after, after.DropPending(new HashSet<string> { "zzz" }));
    }

    [Fact]
    public void A_long_or_empty_message_has_a_short_line()
    {
        Assert.Equal(61, new QueuedMessage(1, 1, "waiting", new string('x', 100), 0, false, null).Preview.Length);
        Assert.Equal("ไฟล์ 2 ไฟล์", new QueuedMessage(1, 1, "waiting", "", 2, false, null).Preview);
    }
}
