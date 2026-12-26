using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>
/// Side sessions (docs/plan-2026-12-16-side-sessions.md WP-C, contract 3.3-3.4): frames as a core with
/// side sessions sends them, the timeline never switching rooms for a list update, sending into the
/// room on screen only when the core said which room is main — and an older core getting the old behaviour.
/// </summary>
public class SideSessionTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";
    private const string Chats = """{"type":"chats","chats":[{"id":1,"kind":"direct","title":"","agents":["mimi"],"preview":""},{"id":2,"kind":"direct","title":"งาน","agents":["mimi"],"preview":""}]}""";

    // Main room 5, its side room 9 (parent 5), and older main room 4 — as a WP0+ core lists them.
    private const string SideHistory = """
        {"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},
         "session":{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5},
         "sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5},{"id":4,"chatId":1,"title":"เก่า"}],
         "defaultSessionId":5,
         "messages":[
           {"id":20,"role":"user","text":"มาเล่นยากซี่กัน","createdAt":"2026-12-16T01:00:00Z","attachments":[],"tools":[]},
           {"id":21,"role":"assistant","agent":"mimi","text":"มาเล่นกัน","createdAt":"2026-12-16T01:00:05Z","attachments":[],"tools":[]}],
         "hasMore":false,"live":null}
        """;

    private const string MainHistory = """
        {"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},
         "session":{"id":5,"chatId":1,"title":"หลัก"},
         "sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5},{"id":4,"chatId":1,"title":"เก่า"}],
         "defaultSessionId":5,
         "messages":[{"id":10,"role":"user","text":"สวัสดี","createdAt":"2026-12-16T01:00:00Z","attachments":[],"tools":[]}],
         "hasMore":false,"live":null}
        """;

    // An older core: no defaultSessionId anywhere, sessions newest-first.
    private const string OldCoreHistory = """
        {"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},
         "session":{"id":4,"chatId":1,"title":"เก่า"},
         "sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":4,"chatId":1,"title":"เก่า"}],
         "messages":[{"id":3,"role":"user","text":"ของเก่า","createdAt":"2026-12-16T01:00:00Z","attachments":[],"tools":[]}],
         "hasMore":false,"live":null}
        """;

    private readonly QueueDispatcher ui = new();

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        return condition();
    });

    private async Task<(MimiSession Session, FakeSocket Socket)> Connect()
    {
        FakeSocket? fake = null;
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Until(() => session.State is SocketState.Online);
        fake.Push(Chats);
        await Until(() => session.Chats.Count == 2);
        return (session, fake);
    }

    private static JsonElement Last(FakeSocket socket, string type)
    {
        lock (socket.Sent) return JsonDocument.Parse(socket.Sent.Last(text => JsonDocument.Parse(text).RootElement.GetProperty("type").GetString() == type)).RootElement;
    }

    private static int Count(FakeSocket socket, string type)
    {
        lock (socket.Sent) return socket.SentTypes().Count(one => one == type);
    }

    [Fact]
    public void Frames_carry_the_side_fields_and_the_client_frames_match()
    {
        var history = Assert.IsType<ServerFrame.ChatHistory>(FrameParser.Parse(SideHistory));
        Assert.Equal(5, history.DefaultSessionId);
        Assert.True(history.Session!.Side);
        Assert.Equal(5, history.Session.ParentId);
        Assert.Equal(0, history.Session.FinishRound);

        var finished = Assert.IsType<ServerFrame.ChatHistory>(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":9,"chatId":1,"side":true,"finishRound":2},"sessions":[],"messages":[],"hasMore":false}"""));
        Assert.Equal(2, finished.Session!.FinishRound);

        // An older core sends neither field: the view answers false/0, and no defaultSessionId arrives.
        var old = Assert.IsType<ServerFrame.ChatHistory>(FrameParser.Parse(OldCoreHistory));
        Assert.Null(old.DefaultSessionId);
        Assert.False(old.Session!.Side);

        var sessions = Assert.IsType<ServerFrame.ChatSessions>(FrameParser.Parse(
            """{"type":"chat-sessions","chatId":1,"sessions":[{"id":5,"chatId":1},{"id":9,"chatId":1,"side":true,"parentId":5,"finishRound":1}],"defaultSessionId":5}"""));
        Assert.Equal((1, 5), (sessions.ChatId, sessions.DefaultSessionId));
        Assert.Equal([5L, 9L], sessions.Sessions.Select(entry => entry.Id));
        Assert.True(sessions.Sessions[1].Side);
        Assert.Equal(1, sessions.Sessions[1].FinishRound);

        Assert.Equal("""{"type":"chat-send","chatId":1,"text":"เล่นต่อ","clientId":"c","sessionId":9,"canAsk":true,"canSide":true}""",
            ClientFrames.ChatSend(1, "เล่นต่อ", [], "c", sessionId: 9));
        // Without a sessionId there is no sessionId field at all (the core's current main room), still canSide.
        Assert.Equal("""{"type":"chat-send","chatId":1,"text":"เล่นต่อ","clientId":"c","canAsk":true,"canSide":true}""",
            ClientFrames.ChatSend(1, "เล่นต่อ", [], "c"));
        Assert.Equal("""{"type":"session-finish","sessionId":9}""", ClientFrames.SessionFinish(9));
    }

    [Fact]
    public void A_side_session_card_is_read_and_a_damaged_one_is_refused()
    {
        CardView Card(string json) => MimiJson.Decode<CardView>(JsonDocument.Parse(json).RootElement)!;
        var opened = Cards.Side(Card("""{"type":"side_session","fallback":"เข้าห้องเกม","data":{"chatId":1,"sessionId":9,"title":"เกมยาก","kind":"opened","round":0}}"""))!;
        Assert.Equal((1L, 9L, "เกมยาก", "opened", 0L), (opened.ChatId, opened.SessionId, opened.Title, opened.Kind, opened.Round));
        var report = Cards.Side(Card("""{"type":"side_session","fallback":"สรุป","data":{"chatId":1,"sessionId":9,"title":"เกมยาก","kind":"report","round":2}}"""))!;
        Assert.Equal(("report", 2L), (report.Kind, report.Round));
        Assert.True(Cards.Knows(Cards.SideSession));

        Assert.Null(Cards.Side(Card("""{"type":"side_session","fallback":"x","data":{"chatId":1,"title":"เกม","kind":"opened","round":0}}""")));
        Assert.Null(Cards.Side(Card("""{"type":"side_session","fallback":"x","data":{"chatId":1,"sessionId":9,"title":"เกม","kind":"closed","round":0}}""")));
        Assert.Null(Cards.Side(Card("""{"type":"side_session","fallback":"x","data":{"chatId":0,"sessionId":9,"title":"เกม","kind":"opened","round":0}}""")));
        Assert.Null(Cards.Side(Card("""{"type":"code_report","fallback":"x","data":{"chatId":1,"sessionId":9,"title":"เกม","kind":"opened","round":0}}""")));
    }

    [Fact]
    public void Chat_sessions_update_the_list_and_the_shown_room_without_switching()
    {
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse(SideHistory));
        Assert.Equal(5, state.DefaultSessionId);
        Assert.Equal(9, state.Session!.Id);
        Assert.True(state.ShowingSide);
        Assert.False(state.ShowingMain);
        Assert.False(state.Latest);
        var messages = state.MessageList;

        state = state.Reduce(FrameParser.Parse(
            """{"type":"chat-sessions","chatId":1,"sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5,"finishRound":1},{"id":4,"chatId":1,"title":"เก่า"}],"defaultSessionId":5}"""));
        // Same room, same messages — only its flags (round, title) follow the list.
        Assert.Equal(9, state.Session!.Id);
        Assert.Equal(1, state.Session.FinishRound);
        Assert.Same(messages, state.MessageList);
        Assert.False(state.Latest);

        // Another chat's list changes nothing at all.
        Assert.Same(state, state.Reduce(FrameParser.Parse(
            """{"type":"chat-sessions","chatId":2,"sessions":[{"id":50,"chatId":2}],"defaultSessionId":50}""")));

        // A new main room elsewhere: still the side room on screen, still not the latest.
        state = state.Reduce(FrameParser.Parse(
            """{"type":"chat-sessions","chatId":1,"sessions":[{"id":6,"chatId":1,"title":"ใหม่"},{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5,"finishRound":1},{"id":5,"chatId":1,"title":"หลัก"}],"defaultSessionId":6}"""));
        Assert.Equal((9L, 6L), (state.Session!.Id, state.DefaultSessionId));
        Assert.False(state.Latest);
        Assert.True(state.ShowingSide);
    }

    [Fact]
    public void Latest_follows_defaultSessionId_not_the_first_room_in_the_list()
    {
        // The side room first in the list (as PutSession of a chat-session would leave it): the main
        // room is still the latest by the core's word.
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":5,"chatId":1},"sessions":[{"id":9,"chatId":1,"side":true,"parentId":5},{"id":5,"chatId":1},{"id":4,"chatId":1}],"defaultSessionId":5,"messages":[],"hasMore":false}"""));
        Assert.True(state.Latest);
        Assert.True(state.ShowingMain);

        var side = state.Reduce(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":9,"chatId":1,"side":true,"parentId":5},"sessions":[{"id":9,"chatId":1,"side":true,"parentId":5},{"id":5,"chatId":1}],"defaultSessionId":5,"messages":[],"hasMore":false}"""));
        Assert.False(side.Latest);
        Assert.False(side.ShowingMain);
    }

    [Fact]
    public void A_chat_session_for_another_room_never_moves_the_screen_unless_it_started_on_the_main_room()
    {
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse(MainHistory));
        Assert.Equal(5, state.Session!.Id);
        Assert.True(state.Latest);

        // Flags of the (new) main room, not started: the list learns it, the screen stays on 5.
        var flagged = state.Reduce(FrameParser.Parse(
            """{"type":"chat-session","chatId":1,"session":{"id":6,"chatId":1,"title":"ใหม่"},"started":false}"""));
        Assert.Equal(5, flagged.Session!.Id);
        Assert.Contains(flagged.SessionList, entry => entry.Id == 6);
        Assert.Same(state.MessageList, flagged.MessageList);

        // Started while the main room is on screen: move there, as before.
        var started = state.Reduce(FrameParser.Parse(
            """{"type":"chat-session","chatId":1,"session":{"id":6,"chatId":1,"title":"ใหม่"},"started":true}"""));
        Assert.Equal(6, started.Session!.Id);
        Assert.Empty(started.MessageList);
        Assert.True(started.Latest);

        // Started while a side room is on screen: the side room stays.
        var side = new ChatTimeline(1).Reduce(FrameParser.Parse(SideHistory));
        var stillSide = side.Reduce(FrameParser.Parse(
            """{"type":"chat-session","chatId":1,"session":{"id":5,"chatId":1,"title":"หลัก"},"started":true}"""));
        Assert.Equal(9, stillSide.Session!.Id);
        Assert.Same(side.MessageList, stillSide.MessageList);
    }

    [Fact]
    public void A_side_room_answer_stays_out_of_the_main_room()
    {
        var main = new ChatTimeline(1).Reduce(FrameParser.Parse(MainHistory));
        var after = main.Reduce(FrameParser.Parse(
            """{"type":"chat-turn-messages","chatId":1,"sessionId":9,"afterId":22,"messages":[{"id":23,"role":"assistant","agent":"mimi","text":"คำตอบในเกม","createdAt":"2026-12-16T01:00:09Z","attachments":[],"tools":[]}]}"""));
        Assert.Equal([10L], after.MessageList.Select(message => message.Id));

        // The room's own batch still lands, and so does one from a core that names no room.
        var side = new ChatTimeline(1).Reduce(FrameParser.Parse(SideHistory));
        foreach (var room in new[] { "\"sessionId\":9,", "" })
        {
            var landed = side.Reduce(FrameParser.Parse(
                $$"""{"type":"chat-turn-messages","chatId":1,{{room}}"afterId":22,"messages":[{"id":23,"role":"assistant","agent":"mimi","text":"คำตอบในเกม","createdAt":"2026-12-16T01:00:09Z","attachments":[],"tools":[]}]}"""));
            Assert.Equal([20L, 21L, 23L], landed.MessageList.Select(message => message.Id));
        }
    }

    [Fact]
    public async Task A_message_still_on_its_way_is_drawn_only_in_its_own_room()
    {
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(SideHistory);
        await Until(() => chat.SideSession);
        chat.Draft = "เล่นต่อ";
        chat.Send();
        Assert.Single(chat.Items.OfType<PendingItem>());

        // Back to the main room before the echo: the side room's bubble is not this room's,
        // and Esc / the stop button have nothing here to take back.
        chat.BackToMain();
        socket.Push(MainHistory);
        await Until(() => chat.Timeline.ShowingMain);
        Assert.Empty(chat.Items.OfType<PendingItem>());
        Assert.False(chat.HasPending);
        var cancels = Count(socket, "cancel-send");
        chat.CancelLatestPending();
        Assert.Equal(cancels, Count(socket, "cancel-send"));

        // A message of the main room is not drawn in the side room either.
        chat.Draft = "คุยต่อ";
        chat.Send();
        Assert.Equal("คุยต่อ", Assert.Single(chat.Items.OfType<PendingItem>()).Text);

        chat.OpenSession(9);
        socket.Push(SideHistory);
        await Until(() => chat.SideSession);
        Assert.Equal("เล่นต่อ", Assert.Single(chat.Items.OfType<PendingItem>()).Text);
        session.End();
    }

    [Fact]
    public async Task A_new_main_room_after_silence_is_the_main_room_and_is_not_named_on_send()
    {
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(MainHistory);
        await Until(() => chat.Timeline.Loaded);

        // The core started a new main session by itself: only chat-session announces it.
        chat.Draft = "กลับมาแล้ว";
        chat.Send();
        socket.Push("""{"type":"chat-session","chatId":1,"session":{"id":11,"chatId":1,"title":""},"started":true}""");
        await Until(() => chat.Timeline.Session?.Id == 11);
        Assert.True(chat.Timeline.ShowingMain);
        Assert.Single(chat.Items.OfType<PendingItem>());

        chat.Draft = "ต่อ";
        chat.Send();
        Assert.False(Last(socket, "chat-send").TryGetProperty("sessionId", out _));
        session.End();
    }

    [Fact]
    public void A_queued_turn_carries_its_session_when_the_core_sends_one()
    {
        var board = new TurnQueueBoard();
        board.Apply(JsonDocument.Parse("""{"items":[{"id":7,"chatId":1,"status":"paused","text":"เล่นต่อ","attachments":0,"sent":false,"clientId":"c-1","sessionId":9},{"id":8,"chatId":1,"status":"waiting","text":"หลัก","attachments":0,"sent":false}]}""").RootElement);
        var items = board.For(1);
        Assert.Equal(9, items[0].SessionId);
        Assert.Null(items[1].SessionId);
    }

    [Fact]
    public async Task Sending_in_a_side_room_stays_there_and_names_the_room()
    {
        Loc.Set("th");
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(SideHistory);
        await Until(() => chat.SideSession);
        Assert.False(chat.OlderRoom);
        Assert.True(chat.OlderSession);
        Assert.True(chat.CoreSupportsSide);
        Assert.Equal("เกมยาก (ห้องลูก)", chat.SessionLabel);

        var opens = Count(socket, "chat-open");
        chat.Draft = "เล่นต่อ";
        chat.Send();
        // No loading of the main room first: the message goes into the side room on screen.
        Assert.Equal(opens, Count(socket, "chat-open"));
        var sent = Last(socket, "chat-send");
        Assert.Equal(9, sent.GetProperty("sessionId").GetInt64());
        Assert.True(sent.GetProperty("canSide").GetBoolean());
        var pending = Assert.Single(chat.Timeline.PendingList);
        Assert.Equal(9, pending.SessionId);
        // The outbox keeps that exact frame, so a dropped link resends it to the same room.
        Assert.True(session.Outbox.TryGet(pending.ClientId, out var entry));
        Assert.Contains("\"sessionId\":9", entry.Frame);

        // Retry after the outbox has forgotten the frame: the bubble's room is used.
        session.Outbox.Fail(pending.ClientId, "no link");
        await Until(() => chat.Items.OfType<PendingItem>().Single().HasFailed);
        session.Outbox.Clear();
        chat.RetryPending(pending.ClientId);
        var retried = socket.Sent.Select(text => JsonDocument.Parse(text).RootElement).Last(frame =>
            frame.GetProperty("type").GetString() == "chat-send" && frame.GetProperty("clientId").GetString() == pending.ClientId);
        Assert.Equal(9, retried.GetProperty("sessionId").GetInt64());

        // Forwarding out of the side room sends no sessionId: the other chat's main room gets it.
        chat.Forward(21, 2);
        var forwarded = Last(socket, "chat-send");
        Assert.Equal(2, forwarded.GetProperty("chatId").GetInt64());
        Assert.False(forwarded.TryGetProperty("sessionId", out _));
        Assert.True(forwarded.GetProperty("canSide").GetBoolean());
        session.End();
    }

    [Fact]
    public async Task Sending_in_the_main_room_sends_no_sessionId_and_an_older_room_names_itself()
    {
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(MainHistory);
        await Until(() => chat.Timeline.Loaded && chat.Timeline.ShowingMain);
        Assert.False(chat.SideSession);
        Assert.False(chat.OlderRoom);

        chat.Draft = "คุยต่อ";
        chat.Send();
        var sent = Last(socket, "chat-send");
        Assert.False(sent.TryGetProperty("sessionId", out _));
        Assert.True(sent.GetProperty("canSide").GetBoolean());
        Assert.Null(Assert.Single(chat.Timeline.PendingList).SessionId);

        // An older main room, core knows side sessions: stay there, name it.
        chat.Open(1, sessionId: 4);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":4,"chatId":1,"title":"เก่า"},"sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":9,"chatId":1,"side":true,"parentId":5},{"id":4,"chatId":1,"title":"เก่า"}],"defaultSessionId":5,"messages":[{"id":3,"role":"user","text":"ของเก่า","createdAt":"2026-12-16T01:00:00Z","attachments":[],"tools":[]}],"hasMore":false,"live":null}""");
        await Until(() => chat.OlderRoom);
        var opens = Count(socket, "chat-open");
        chat.Draft = "แก้ข้อความเก่า";
        chat.Send();
        Assert.Equal(opens, Count(socket, "chat-open"));
        Assert.Equal(4, Last(socket, "chat-send").GetProperty("sessionId").GetInt64());
        session.End();
    }

    [Fact]
    public async Task An_older_core_gets_the_old_behaviour_sending_from_an_older_room()
    {
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(OldCoreHistory);
        await Until(() => chat.OlderSession);
        Assert.False(chat.CoreSupportsSide);
        Assert.False(chat.SideSession);
        Assert.True(chat.OlderRoom);

        var opens = Count(socket, "chat-open");
        chat.Draft = "ใหม่";
        chat.Send();
        // The main (newest) room is loaded first, and the send carries no sessionId an old core would drop.
        Assert.Equal(opens + 1, Count(socket, "chat-open"));
        Assert.False(Last(socket, "chat-open").TryGetProperty("sessionId", out _));
        var sent = Last(socket, "chat-send");
        Assert.False(sent.TryGetProperty("sessionId", out _));
        Assert.Null(Assert.Single(chat.Timeline.PendingList).SessionId);
        session.End();
    }

    [Fact]
    public async Task Finishing_and_leaving_a_side_room_and_the_session_menu_data()
    {
        Loc.Set("th");
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(SideHistory);
        await Until(() => chat.SideSession);

        // The menu lists the side room indented under its mother, marked as a side room.
        Assert.Equal([5L, 9L, 4L], chat.SessionChoices.Select(choice => choice.Id));
        var side = chat.SessionChoices[1];
        Assert.True(side.Side);
        Assert.StartsWith("  ↳ ", side.Label);
        Assert.Contains("ห้องลูก", side.Label);
        Assert.True(side.Current);

        // Rewind is main-room only, side room included.
        Assert.Equal("ย้อนกลับได้เฉพาะใน session ล่าสุด", chat.RewindProblem(20));

        chat.FinishSide();
        Assert.Equal("""{"type":"session-finish","sessionId":9}""", socket.Sent.Last());
        // The summary is a model call: the button says so and is not pressed twice; a refusal frees it.
        Assert.False(chat.CanFinishSide);
        Assert.Equal("กำลังสรุป…", chat.FinishSideLabel);
        chat.FinishSide();
        Assert.Equal(1, Count(socket, "session-finish"));
        socket.Push("""{"type":"error","message":"ยังไม่มีอะไรใหม่ให้สรุป","requestType":"session-finish"}""");
        await Until(() => chat.CanFinishSide);
        Assert.Equal("ยังไม่มีอะไรใหม่ให้สรุป", chat.Error);
        // The round goes up when the report is in the main room.
        chat.FinishSide();
        Assert.False(chat.CanFinishSide);
        socket.Push("""{"type":"chat-sessions","chatId":1,"defaultSessionId":5,"sessions":[{"id":5,"chatId":1,"title":"หลัก"},{"id":9,"chatId":1,"title":"เกมยาก","side":true,"parentId":5,"finishRound":1},{"id":4,"chatId":1,"title":"เก่า"}]}""");
        await Until(() => chat.CanFinishSide);
        Assert.Equal("สรุปแล้ว ผลสรุปอยู่ในห้องหลัก", chat.Info);
        Assert.Equal("จบและสรุป", chat.FinishSideLabel);

        chat.BackToMain();
        Assert.False(Last(socket, "chat-open").TryGetProperty("sessionId", out _));

        // In the main room, finishing sends nothing.
        socket.Push(MainHistory);
        await Until(() => chat.Timeline.ShowingMain);
        var finishes = Count(socket, "session-finish");
        chat.FinishSide();
        Assert.Equal(finishes, Count(socket, "session-finish"));
        session.End();
    }

    [Fact]
    public async Task Opening_the_main_room_from_the_menu_uses_no_sessionId_when_the_core_names_it()
    {
        var (session, socket) = await Connect();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push(SideHistory);
        await Until(() => chat.SideSession);

        // SessionList[0] is the main room here, but the choice goes by defaultSessionId:
        // opening the main room asks for no sessionId, opening the side room asks for 9.
        chat.OpenSession(5);
        Assert.False(Last(socket, "chat-open").TryGetProperty("sessionId", out _));
        chat.OpenSession(9);
        Assert.Equal(9, Last(socket, "chat-open").GetProperty("sessionId").GetInt64());
        session.End();
    }
}
