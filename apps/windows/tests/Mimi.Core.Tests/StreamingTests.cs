using System.Collections.Specialized;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>
/// A streaming answer must cost one update per UI turn, not one per token: the live row keeps its object
/// while only the words grow, and the deltas waiting between two turns are folded into one drawing.
/// </summary>
public class StreamingTests
{
    private const string RunStart = """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""";

    private readonly QueueDispatcher ui = new();

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        if (condition()) return true;
        // One interval on: what arrived meanwhile is drawn, as one update.
        ui.Advance(TimeSpan.FromMilliseconds(33));
        ui.Pump();
        return condition();
    });

    private static string Delta(string text) =>
        "{\"type\":\"chat-event\",\"chatId\":1,\"sessionId\":1,\"agent\":\"mimi\",\"event\":{\"type\":\"text-delta\",\"text\":\"" + text + "\"}}";

    private static string Reasoning(string text) =>
        "{\"type\":\"chat-event\",\"chatId\":1,\"sessionId\":1,\"agent\":\"mimi\",\"event\":{\"type\":\"reasoning-delta\",\"text\":\"" + text + "\"}}";

    private static ThinkingRow Hint(ChatViewModel chat) => chat.Items.OfType<LiveItem>().Single().Visual.OfType<ThinkingRow>().Single();

    private async Task<(MimiSession Session, FakeSocket Socket, ChatViewModel Chat)> Open()
    {
        FakeSocket? fake = null;
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => fake is not null);
        fake!.Push("""{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""");
        await Until(() => session.State is SocketState.Online);
        var chat = new ChatViewModel(session);
        chat.Open(1);
        fake.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        return (session, fake, chat);
    }

    private static string ShownText(ChatViewModel chat) => string.Concat(chat.Items.OfType<LiveItem>().Single().Parts.OfType<string>());

    [Fact]
    public async Task A_long_stream_keeps_the_live_row_while_only_its_words_grow()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        socket.Push(Delta("first "));
        await Until(() => chat.Items.OfType<LiveItem>().Any() && ShownText(chat) == "first ");
        var row = chat.Items.OfType<LiveItem>().Single();

        var replaces = 0;
        chat.Items.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Replace) replaces++;
        };
        for (var i = 0; i < 500; i++) socket.Push(Delta("word "));
        await Until(() => ShownText(chat).Length >= "first ".Length + 500 * "word ".Length);

        Assert.Same(row, chat.Items.OfType<LiveItem>().Single());
        Assert.Equal(0, replaces);
        session.End();
    }

    [Fact]
    public async Task A_tool_row_is_a_structure_change_and_replaces_the_live_row()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        socket.Push(Delta("looking "));
        await Until(() => chat.Items.OfType<LiveItem>().Any() && ShownText(chat) == "looking ");
        var row = chat.Items.OfType<LiveItem>().Single();

        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"tool-call","call":{"id":"t1","name":"read_file","input":{"path":"a.txt"}}}}""");
        await Until(() => chat.Items.OfType<LiveItem>().Any(item => item.Visual.OfType<ToolRow>().Any()));

        Assert.NotSame(row, chat.Items.OfType<LiveItem>().Single());
        session.End();
    }

    [Fact]
    public async Task Run_finish_puts_the_final_text_in_the_live_row()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        socket.Push(Delta("streamed "));
        socket.Push(Delta("words"));
        await Until(() => chat.Items.OfType<LiveItem>().Any() && ShownText(chat) == "streamed words");

        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"The final answer."}}""");
        await Until(() => chat.Timeline.Live is { Finished: true });

        Assert.Equal("The final answer.", ShownText(chat));
        session.End();
    }

    [Fact]
    public async Task The_first_words_of_an_answer_are_drawn_without_waiting_for_the_interval()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        socket.Push(Delta("first "));
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();

        // No clock advance: the first words of an answer are not held back.
        Assert.Equal("first ", ShownText(chat));
        session.End();
    }

    [Fact]
    public async Task Tokens_arriving_faster_than_the_interval_are_drawn_once_per_interval()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        var updates = 0;
        chat.Grew += () => updates++;

        socket.Push(Delta("a"));
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();
        Assert.Equal(1, updates); // the first words, at once

        for (var i = 0; i < 20; i++) socket.Push(Delta($"{i} "));
        await Wait.Until(() => ui.Count >= 20);
        ui.Pump();
        Assert.Equal(1, updates); // nothing drawn before the interval, whatever arrived

        ui.Advance(TimeSpan.FromMilliseconds(33));
        ui.Pump();
        Assert.Equal(2, updates); // all twenty tokens as one drawing
        Assert.Equal("a" + string.Concat(Enumerable.Range(0, 20).Select(i => $"{i} ")), ShownText(chat));
        session.End();
    }

    [Fact]
    public async Task A_run_finish_right_after_a_delta_shows_the_final_text_at_once()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        socket.Push(Delta("streamed "));
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();
        socket.Push(Delta("words"));
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();
        Assert.Equal("streamed ", ShownText(chat)); // the second delta is held for the interval

        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"The final answer."}}""");
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();

        // The words still waiting were drawn first, and the final text is there without the interval.
        Assert.Equal("The final answer.", ShownText(chat));
        session.End();
    }

    [Fact]
    public async Task Deltas_between_two_ui_turns_are_drawn_as_one_update()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        var updates = 0;
        chat.Grew += () => updates++;
        for (var i = 0; i < 50; i++) socket.Push(Delta($"{i} "));
        // Every frame waits in the UI queue before the next turn runs.
        await Wait.Until(() => ui.Count >= 50);
        ui.Pump();

        Assert.Equal(1, updates);
        Assert.Equal(string.Concat(Enumerable.Range(0, 50).Select(i => $"{i} ")), ShownText(chat));
        session.End();
    }

    [Fact]
    public async Task Reasoning_tokens_are_drawn_once_per_interval_not_once_per_token()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        var updates = 0;
        chat.Grew += () => updates++;

        socket.Push(Reasoning("a"));
        await Wait.Until(() => ui.Count >= 1);
        ui.Pump();
        Assert.Equal(1, updates); // the first words, at once

        for (var i = 0; i < 20; i++) socket.Push(Reasoning($"{i} "));
        await Wait.Until(() => ui.Count >= 20);
        ui.Pump();
        Assert.Equal(1, updates); // nothing drawn before the interval, whatever arrived

        ui.Advance(TimeSpan.FromMilliseconds(33));
        ui.Pump();
        Assert.Equal(2, updates); // all twenty tokens as one drawing
        Assert.Equal("a" + string.Concat(Enumerable.Range(0, 20).Select(i => $"{i} ")), Hint(chat).Text);
        session.End();
    }

    [Fact]
    public async Task The_silence_watch_says_so_after_30_seconds_and_clears_when_a_frame_arrives()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());
        var hint = Hint(chat);
        Assert.False(hint.HasQuiet);

        for (var i = 0; i < ChatViewModel.QuietAfterSeconds; i++)
        {
            ui.Advance(TimeSpan.FromSeconds(1));
            ui.Pump();
        }
        Assert.True(hint.HasQuiet);
        // The thinking counter is still running: no reply yet, no seconds to count.
        Assert.Equal(Loc.T("chat.no_reply_yet"), hint.Quiet);
        Assert.DoesNotContain($"{ChatViewModel.QuietAfterSeconds}", hint.Quiet);

        socket.Push(Delta("มาแล้ว"));
        await Until(() => ShownText(chat) == "มาแล้ว");
        Assert.False(hint.HasQuiet);

        // The answer began, so thinking settled: the watch counts seconds again.
        for (var i = 0; i < ChatViewModel.QuietAfterSeconds; i++)
        {
            ui.Advance(TimeSpan.FromSeconds(1));
            ui.Pump();
        }
        Assert.True(hint.HasQuiet);
        Assert.Contains($"{ChatViewModel.QuietAfterSeconds}", hint.Quiet);

        socket.Push(Delta("อีก"));
        await Until(() => ShownText(chat) == "มาแล้วอีก");
        Assert.False(hint.HasQuiet);
        session.End();
    }

    [Fact]
    public async Task The_thinking_counter_runs_from_the_turn_start_even_without_reasoning()
    {
        var (session, socket, chat) = await Open();
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        chat.Clock = () => now;
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());
        var hint = Hint(chat);
        Assert.True(hint.HasLabel, "the wait shows at once, with no reasoning at all");

        for (var i = 0; i < 3; i++)
        {
            now += TimeSpan.FromSeconds(1);
            ui.Advance(TimeSpan.FromSeconds(1));
            ui.Pump();
        }
        Assert.Contains("3", hint.Label);
        session.End();
    }

    [Fact]
    public async Task A_quick_answer_shows_no_thought_header()
    {
        var (session, socket, chat) = await Open();
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        chat.Clock = () => now;
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        now += TimeSpan.FromSeconds(1);
        socket.Push(Delta("เร็ว"));
        await Until(() => ShownText(chat) == "เร็ว");

        Assert.Null(chat.Timeline.Live!.Thinking);
        Assert.False(Hint(chat).HasLabel);
        session.End();
    }

    [Fact]
    public async Task A_slow_answer_keeps_the_thought_header()
    {
        var (session, socket, chat) = await Open();
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        chat.Clock = () => now;
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        now += TimeSpan.FromSeconds(4);
        socket.Push(Delta("ช้า"));
        await Until(() => ShownText(chat) == "ช้า");

        var thinking = chat.Timeline.Live!.Thinking;
        Assert.NotNull(thinking);
        Assert.False(thinking!.Running);
        Assert.Equal(TimeSpan.FromSeconds(4), thinking.Elapsed(now));
        Assert.Contains("4", Hint(chat).Label);
        session.End();
    }

    [Fact]
    public async Task An_empty_reasoning_delta_starts_thinking_without_an_expander()
    {
        var (session, socket, chat) = await Open();
        socket.Push(RunStart);
        await Until(() => chat.Items.OfType<LiveItem>().Any());

        socket.Push(Reasoning(""));
        await Until(() => chat.Timeline.Live?.Thinking is { Running: true } && chat.Items.OfType<LiveItem>().Any());
        var hint = Hint(chat);
        Assert.True(hint.HasLabel);
        Assert.False(hint.HasText, "no reasoning text arrived");
        hint.Toggle();
        Assert.False(hint.ShowsText, "nothing to expand");
        session.End();
    }

    [Fact]
    public void Complete_markdown_blocks_are_reused_when_the_answer_grows()
    {
        var before = MessageFormat.Blocks("Intro line\n### หัวข้อ\nbody");
        var after = MessageFormat.Blocks("Intro line\n### หัวข้อ\nbody grows");
        Assert.Equal(3, before.Count);
        // The heading and the paragraph before it are complete: only the last block is built again.
        Assert.Equal(2, MessageFormat.CommonPrefix(before, after));
        Assert.Equal(before.Count, MessageFormat.CommonPrefix(before, before));

        // Words added after a finished block keep every earlier block.
        var grown = MessageFormat.Blocks("Intro line\n### หัวข้อ\nbody grows\n\nnext part");
        Assert.Equal(2, MessageFormat.CommonPrefix(after, grown));

        // An open code fence turns into a real code block: nothing before it may be reused.
        Assert.Equal(0, MessageFormat.CommonPrefix(MessageFormat.Blocks("```\ncode"), MessageFormat.Blocks("```\ncode\n```\nafter")));
    }
}
