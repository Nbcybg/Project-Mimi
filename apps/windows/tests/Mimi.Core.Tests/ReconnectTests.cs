using Mimi.Core.Net;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>What survives a lost connection: the open chat catches up (realtime.md 7.3) and says whether it is looked at (7.2).</summary>
public class ReconnectTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"Mimi"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";
    private const string User1 = """{"id":1,"role":"user","agent":"","text":"hi","createdAt":"2026-11-29T10:00:00Z"}""";
    private const string Answer2 = """{"id":2,"role":"assistant","agent":"mimi","text":"full answer","createdAt":"2026-11-29T10:00:05Z"}""";

    private readonly QueueDispatcher ui = new();
    private FakeSocket? fake;

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        if (condition()) return true;
        // One interval on: a held batch of streamed words is drawn.
        ui.Advance(TimeSpan.FromMilliseconds(33));
        ui.Pump();
        return condition();
    }, 5000);

    private async Task Settle()
    {
        await Task.Delay(200);
        ui.Pump();
    }

    private static string History(string messages, string extra = "\"live\":null", string sessions = "[]", bool hasMore = false) =>
        $$"""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":{{sessions}},"messages":{{messages}},"hasMore":{{(hasMore ? "true" : "false")}},{{extra}}}""";

    private static string Event(string json) => $$"""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{{json}}}""";

    private async Task<(MimiSession Session, ChatViewModel Chat)> Open()
    {
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", false, 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Until(() => session.State is SocketState.Online);
        var chat = new ChatViewModel(session);
        chat.Open(1);
        fake.Push(History("[]"));
        await Until(() => chat.Timeline.Loaded);
        fake.Push($$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{{User1}}}""");
        await Until(() => chat.Timeline.LastMessageId == 1);
        return (session, chat);
    }

    private async Task Reconnect(MimiSession session, string welcome = Welcome)
    {
        var old = fake!;
        old.Close(1006);
        await Wait.Until(() => !ReferenceEquals(fake, old), 5000);
        fake!.Push(welcome);
        await Until(() => session.State is SocketState.Online && fake.Sent.Any(text => text.Contains("chat-open")));
        Assert.Contains("\"afterId\":1", fake.Sent.Last(text => text.Contains("chat-open")));
    }

    private string[] ChatOpens()
    {
        lock (fake!.Sent) return fake.Sent.Where(text => text.Contains("\"chat-open\"")).ToArray();
    }

    [Fact]
    public async Task An_answer_that_finished_while_away_leaves_no_streaming_bubble_behind()
    {
        var (session, chat) = await Open();
        fake!.Push(Event("""{"type":"text-delta","text":"full ans"}"""));
        await Until(() => chat.Items.OfType<LiveItem>().Any());
        await Reconnect(session);
        fake!.Push(History($"[{Answer2}]", "\"afterId\":1,\"live\":null"));
        await Until(() => chat.Timeline.MessageList.Count == 2);
        Assert.Empty(chat.Items.OfType<LiveItem>());
    }

    [Fact]
    public async Task An_answer_still_streaming_takes_the_cores_snapshot_with_what_was_missed()
    {
        var (session, chat) = await Open();
        fake!.Push(Event("""{"type":"text-delta","text":"AAA "}"""));
        await Until(() => chat.Items.OfType<LiveItem>().Any());
        await Reconnect(session);
        fake!.Push(History("[]", """ "afterId":1,"live":{"sessionId":1,"agent":"mimi","model":"m","text":"AAA BBB ","rounds":1,"tools":[],"attachments":[],"pendingPermissions":[]} """));
        fake.Push(Event("""{"type":"text-delta","text":"CCC"}"""));
        await Until(() => chat.Items.OfType<LiveItem>().Any(item => item.Parts.OfType<string>().Contains("AAA BBB CCC")));
    }

    [Fact]
    public async Task A_message_stored_while_away_replaces_its_waiting_bubble()
    {
        var (session, chat) = await Open();
        chat.Draft = "second";
        chat.Send();
        Assert.Single(chat.Items.OfType<PendingItem>());
        await Reconnect(session);
        var stored = $$"""{"id":3,"role":"user","agent":"","text":"second","createdAt":"{{DateTimeOffset.UtcNow:O}}"}""";
        fake!.Push(History($"[{stored}]", "\"afterId\":1,\"live\":null"));
        await Until(() => chat.Timeline.MessageList.Count == 2);
        Assert.Empty(chat.Items.OfType<PendingItem>());
    }

    [Fact]
    public async Task A_question_answered_elsewhere_while_away_goes()
    {
        var (session, chat) = await Open();
        fake!.Push(Event("""{"type":"permission-request","request":{"id":"p1","agent":"mimi","tool":"x","risk":"write","summary":"s","chatId":1}}"""));
        await Until(() => chat.Items.OfType<PermissionItem>().Any());
        await Reconnect(session);
        fake!.Push(History("[]", "\"afterId\":1,\"live\":null"));
        await Settle();
        Assert.Empty(chat.Items.OfType<PermissionItem>());
    }

    [Fact]
    public async Task Welcome_draws_this_chats_and_background_questions_but_not_another_chats()
    {
        var (session, chat) = await Open();
        const string pending = """
            "pendingPermissions":[{"id":"mine","tool":"x","summary":"here","chatId":1},{"id":"background","tool":"x","summary":"no chat"},{"id":"other","tool":"x","summary":"chat 99","chatId":99}]
            """;
        await Reconnect(session, Welcome.Replace("\"pendingPermissions\":[]", pending.Trim()));
        await Until(() => chat.Items.OfType<PermissionItem>().Any());
        Assert.Equal(["mine", "background"], chat.Items.OfType<PermissionItem>().Select(item => item.Request.Id));
    }

    [Fact]
    public async Task What_was_going_on_is_forgotten_with_the_lost_connection()
    {
        var (session, chat) = await Open();
        fake!.Push("""{"type":"chat-transcribing","chatId":1,"on":true}""");
        await Until(() => chat.Transcribing);
        await Reconnect(session);
        await Until(() => !chat.Transcribing);
    }

    [Fact]
    public async Task A_catch_up_with_more_to_come_asks_on_from_its_last_message()
    {
        var (session, chat) = await Open();
        await Reconnect(session);
        fake!.Push(History($"[{Answer2}]", "\"afterId\":1,\"live\":null", hasMore: true));
        await Until(() => ChatOpens().Any(text => text.Contains("\"afterId\":2")));
        // The older-messages link is about the top of the list: a catch-up does not touch it.
        Assert.False(chat.HasMore);
    }

    [Fact]
    public async Task A_session_that_began_while_away_is_opened()
    {
        var (session, chat) = await Open();
        await Reconnect(session);
        var before = ChatOpens().Length;
        fake!.Push(History("[]", "\"afterId\":1,\"live\":null", sessions: """[{"id":2,"chatId":1},{"id":1,"chatId":1}]"""));
        await Until(() => ChatOpens().Length > before);
        var asked = ChatOpens()[^1];
        Assert.DoesNotContain("sessionId", asked);
        Assert.DoesNotContain("afterId", asked);
    }

    [Fact]
    public async Task Reloading_a_chat_in_a_hidden_window_does_not_claim_it_is_looked_at()
    {
        var (_, chat) = await Open();
        chat.Visible(false);
        lock (fake!.Sent) fake.Sent.Clear();
        fake.Push("""{"type":"chat-changed","chatId":1,"sessionId":1}""");
        await Until(() => ChatOpens().Length > 0);
        await Settle();
        lock (fake.Sent) Assert.DoesNotContain(fake.Sent, text => text.Contains("\"visible\":true"));
    }

    [Fact]
    public async Task A_card_still_waiting_is_asked_for_again_as_its_decision_changes_an_older_message()
    {
        var (_, chat) = await Open();
        static string Card(string status) =>
            $$$"""{"id":2,"role":"assistant","agent":"mimi","text":"approve?","createdAt":"2026-11-29T10:00:05Z","approval":{"id":7,"status":"{{{status}}}"}}""";
        const string later = """{"id":3,"role":"assistant","agent":"mimi","text":"meanwhile","createdAt":"2026-11-29T10:00:09Z"}""";
        fake!.Push($$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{{Card("pending")}}}""");
        fake.Push($$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{{later}}}""");
        await Until(() => chat.Timeline.LastMessageId == 3);
        fake.Push("""{"type":"chat-changed","chatId":1,"sessionId":1}""");
        await Until(() => ChatOpens().Any(text => text.Contains("\"afterId\":1")));
        fake.Push(History($"[{Card("approved")},{later}]", "\"afterId\":1,\"live\":null"));
        await Until(() => chat.Items.OfType<MessageItem>().Any(item => item.Id == 2 && !item.WaitsForApproval));
    }

    // ---------- the window coming back (MimiSocket.Wake) ----------

    private static async Task<(MimiSocket Socket, List<FakeSocket> Made)> Idle()
    {
        var made = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var next = new FakeSocket();
            lock (made) made.Add(next);
            return next;
        }, () => ("http://localhost:8787", "t"), "1.0", quietAfter: TimeSpan.FromMilliseconds(100), probeFor: TimeSpan.FromMilliseconds(600));
        socket.Start();
        await Wait.Until(() => made.Count == 1);
        made[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        await Task.Delay(200); // quiet for longer than the threshold
        return (socket, made);
    }

    [Fact]
    public async Task Waking_a_quiet_socket_that_answers_keeps_it_and_asks_once()
    {
        var (socket, made) = await Idle();
        using var _ = socket;
        socket.Wake();
        socket.Wake(); // the focus again while the answer is awaited
        await Wait.Until(() => made[0].SentTypes().Contains("ping"));
        made[0].Push("""{"type":"pong"}""");
        await Task.Delay(900);
        Assert.True(socket.IsOnline);
        Assert.Single(made);
        Assert.Single(made[0].SentTypes(), type => type == "ping");
    }

    [Fact]
    public async Task Waking_a_quiet_socket_that_stays_silent_replaces_it()
    {
        var (socket, made) = await Idle();
        using var _ = socket;
        socket.Wake();
        await Wait.Until(() => made.Count == 2, 5000);
    }
}
