using Mimi.Core.Chat;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>Frames as a core sent them (recorded from a local core, docs/native/realtime.md 4.2) — the Android app's cases.</summary>
public class ChatTimelineTests
{
    private static readonly string[] Turn =
    [
        """{"type":"busy","chatId":1}""",
        """{"type":"chat-session","chatId":1,"session":{"id":1,"chatId":1,"title":"","summary":"","auto":true,"createdAt":"x","lastMessageAt":"x","readAt":"x","unread":false},"started":true}""",
        """{"type":"chat-message","chatId":1,"sessionId":1,"message":{"id":1,"role":"user","agent":"","text":"สวัสดี","createdAt":"x","attachments":[],"tools":[],"replyTo":null,"forwardedFrom":null,"clientId":"c-1"}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","traceId":"t","agent":"mimi","model":"mock/m1","userMessageId":1}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"สวัสดี"}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"ค่ะ "}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"tool-call","call":{"id":"k1","name":"web_search","input":{"q":"x"}},"risk":"read"}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"tool-result","result":{"callId":"k1","name":"web_search","ok":true,"output":"found"}}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"**ทดสอบ**"}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"usage","round":1,"usage":{"inputTokens":1,"outputTokens":1,"cachedTokens":0,"costUsd":0}}}""",
        """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","traceId":"t","reason":"stop","rounds":1,"usage":{},"contextTokens":1,"text":"**ทดสอบ**","speech":{"emotion":"ยินดี"}}}""",
    ];

    private static ChatTimeline Fold(ChatTimeline state, IEnumerable<string> frames) =>
        frames.Aggregate(state, (current, json) => current.Reduce(FrameParser.Parse(json)));

    // Quotes written as ' to keep the frames readable.
    private static string Ev(string agent, string body) =>
        ("{'type':'chat-event','chatId':1,'sessionId':1,'agent':'" + agent + "','event':{" + body + "}}").Replace('\'', '"');

    [Fact]
    public void The_new_thinking_frames_parse()
    {
        Assert.Equal(new AgentEvent.ReasoningDelta("คิดอยู่"), FrameParser.ParseEvent(System.Text.Json.JsonDocument.Parse("""{"type":"reasoning-delta","text":"คิดอยู่"}""").RootElement));
        Assert.Equal(new AgentEvent.ToolInputStart("c1", "write_file"), FrameParser.ParseEvent(System.Text.Json.JsonDocument.Parse("""{"type":"tool-input-start","id":"c1","name":"write_file"}""").RootElement));
    }

    [Fact]
    public void Thinking_then_text_stays_in_one_bubble_and_keeps_what_it_thought()
    {
        var at = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var state = new ChatTimeline(1, Session: new SessionView(1, 1)).Reduce(
            FrameParser.Parse(Ev("mimi", "'type':'run-start','agent':'mimi','model':'m'")), at);
        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'reasoning-delta','text':'คิดก่อน '")), at.AddSeconds(2));
        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'reasoning-delta','text':'แล้วตอบ'")), at.AddSeconds(4));
        var thinking = state.Live!.Thinking!;
        Assert.True(thinking.Running);
        Assert.Equal("คิดก่อน แล้วตอบ", thinking.Text);
        Assert.Equal(at, thinking.StartedAt); // counted from the start of the turn
        Assert.Equal(TimeSpan.FromSeconds(4), thinking.Elapsed(at.AddSeconds(4)));

        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'text-delta','text':'คำตอบ'")), at.AddSeconds(16));
        var bubble = state.Live!;
        Assert.False(bubble.Thinking!.Running);
        Assert.Equal(TimeSpan.FromSeconds(16), bubble.Thinking.Elapsed(at.AddSeconds(16)));
        // Still the same bubble: the answer joined the thinking, it did not replace it.
        Assert.Equal("คำตอบ", Assert.IsType<LiveSegment.Text>(Assert.Single(bubble.Segments)).Raw);
        Assert.Equal("คิดก่อน แล้วตอบ", bubble.Thinking.Text);
    }

    [Fact]
    public void A_tool_being_written_is_named_until_its_call_is_complete()
    {
        var at = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var state = new ChatTimeline(1, Session: new SessionView(1, 1)).Reduce(
            FrameParser.Parse(Ev("mimi", "'type':'run-start','agent':'mimi','model':'m'")), at);
        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'reasoning-delta','text':'คิด'")), at);
        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'tool-input-start','id':'c1','name':'write_file'")), at.AddSeconds(3));
        Assert.Equal("write_file", state.Live!.WritingTool);
        // Writing the arguments is still working: the thinking counter did not stop for it.
        Assert.True(state.Live.Thinking!.Running);
        state = state.Reduce(FrameParser.Parse(Ev("mimi", "'type':'tool-call','call':{'id':'c1','name':'write_file','input':{'path':'a.txt'}}")), at.AddSeconds(9));
        Assert.Null(state.Live!.WritingTool);
        Assert.False(state.Live.Thinking!.Running);
    }

    [Fact]
    public void The_live_snapshot_restores_thinking_and_the_tool_being_written()
    {
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse(
            """{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false,"live":{"sessionId":1,"agent":"mimi","model":"m","text":"","rounds":0,"usage":{"inputTokens":0,"outputTokens":0,"cachedTokens":0,"costUsd":0},"tools":[],"attachments":[],"pendingPermissions":[],"thinking":true,"thinkingSince":"2026-12-19T03:00:00Z","writingTool":"write_file"}}"""));
        var bubble = state.Live!;
        Assert.True(bubble.Thinking!.Running);
        Assert.Equal(DateTimeOffset.Parse("2026-12-19T03:00:00Z"), bubble.Thinking.StartedAt);
        Assert.Equal("write_file", bubble.WritingTool);
    }

    [Fact]
    public void A_handoff_and_a_sub_agent_show_who_is_working_until_the_next_run()
    {
        var start = Fold(new ChatTimeline(1), ["""{"type":"busy","chatId":1}""", Ev("mimi", "'type':'run-start','agent':'mimi','model':'m'")]);
        var sub = Fold(start, [Ev("mimi", "'type':'agent-activity','agent':'coder','event':{'type':'text-delta','text':'x'}")]);
        Assert.Equal("coder", sub.SubAgent);
        var handoff = Fold(sub, [Ev("mimi", "'type':'run-finish','reason':'handoff','rounds':1,'usage':{},'text':'','handoff':{'to':'milo'}")]);
        Assert.Equal(("mimi", "milo"), (handoff.HandoffFrom, handoff.HandoffTo));
        Assert.Null(handoff.SubAgent);
        var next = Fold(handoff, [Ev("milo", "'type':'run-start','agent':'milo','model':'m'")]);
        Assert.Null(next.HandoffTo);
    }

    [Fact]
    public void A_streamed_turn_becomes_a_bubble_with_tools_then_the_stored_messages_replace_it()
    {
        var state = Fold(new ChatTimeline(1).AddPending(new PendingMessage("c-1", "สวัสดี", [])), Turn);
        Assert.True(state.Busy);
        Assert.Empty(state.PendingList);
        Assert.Equal([1L], state.MessageList.Select(message => message.Id));
        var live = state.Live!;
        Assert.Equal("mimi", live.Agent);
        Assert.True(live.Finished);
        Assert.Equal("ยินดี", live.Speech?.Emotion);
        Assert.Collection(live.Segments,
            segment => Assert.Equal("สวัสดีค่ะ ", Assert.IsType<LiveSegment.Text>(segment).Raw),
            segment => Assert.True(Assert.IsType<LiveSegment.Tool>(segment).Ok),
            segment => Assert.Equal("**ทดสอบ**", Assert.IsType<LiveSegment.Text>(segment).Raw));

        state = Fold(state,
        [
            """{"type":"chat-turn-messages","chatId":1,"sessionId":1,"afterId":1,"messages":[{"id":2,"role":"assistant","agent":"mimi","text":"**ทดสอบ**","speech":{"emotion":"ยินดี"},"createdAt":"x","attachments":[],"tools":[{"name":"web_search","summary":"x"}]}]}""",
            """{"type":"busy","chatId":1,"done":true}""",
        ]);
        Assert.Null(state.Live);
        Assert.Equal([1L, 2L], state.MessageList.Select(message => message.Id));
        Assert.False(state.Busy);
    }

    [Fact]
    public void Frames_of_another_chat_or_an_older_session_change_nothing()
    {
        var start = new ChatTimeline(1, Session: new SessionView(5, 1));
        Assert.Same(start, start.Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":2,"sessionId":9,"agent":"a","event":{"type":"text-delta","text":"x"}}""")));
        Assert.Same(start, start.Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":1,"sessionId":4,"agent":"a","event":{"type":"text-delta","text":"x"}}""")));
    }

    [Fact]
    public void A_failed_send_marks_the_pending_bubble_and_a_turn_error_becomes_a_note()
    {
        var state = new ChatTimeline(1).AddPending(new PendingMessage("c-9", "x", []));
        state = state.Reduce(FrameParser.Parse("""{"type":"error","message":"Chat #1 does not exist.","code":"E-CONFIG","clientId":"c-9","requestType":"chat-send"}"""));
        Assert.Equal("[E-CONFIG] Chat #1 does not exist.", Assert.Single(state.PendingList).Failed);
        state = state.Reduce(FrameParser.Parse("""{"type":"error","message":"rate","code":"E-RATE-429","chatId":1}"""));
        Assert.Equal("[E-RATE-429] rate", Assert.Single(state.NoteList).Text);
    }

    [Fact]
    public void A_stored_failure_message_replaces_its_transient_note()
    {
        var frames = new[]
        {
            """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"run-finish","reason":"error","error":"the model sent nothing","errorCode":"E-TIMEOUT"}}""",
            """{"type":"chat-turn-messages","chatId":1,"sessionId":1,"messages":[{"id":9,"role":"assistant","agent":"a","text":"ผิดพลาด [E-TIMEOUT]: the model sent nothing"}]}""",
        };
        var state = Fold(new ChatTimeline(1, Session: new SessionView(1, 1)), frames);
        Assert.Empty(state.NoteList);
        Assert.Equal("ผิดพลาด [E-TIMEOUT]: the model sent nothing", Assert.Single(state.MessageList).Text);
    }

    [Fact]
    public void AfterId_adds_only_newer_messages_and_an_older_page_goes_in_front()
    {
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":5,"role":"user","text":"a"},{"id":6,"role":"assistant","text":"b"}],"hasMore":true}"""));
        state = state.Reduce(FrameParser.Parse("""{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":7,"role":"user","text":"c"}],"hasMore":false,"afterId":6}"""));
        Assert.Equal([5L, 6L, 7L], state.MessageList.Select(message => message.Id));
        state = state.Reduce(FrameParser.Parse("""{"type":"chat-history","chat":{"id":1,"kind":"direct"},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":3,"role":"user","text":"z"}],"hasMore":false,"beforeId":5}"""));
        Assert.Equal([3L, 5L, 6L, 7L], state.MessageList.Select(message => message.Id));
        Assert.False(state.HasMore);
    }

    [Fact]
    public void A_handoff_keeps_the_first_answer_until_the_turns_messages_come()
    {
        var state = Fold(new ChatTimeline(1, Session: new SessionView(1, 1)),
        [
            """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"run-start","agent":"a","model":"m"}}""",
            """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"text-delta","text":"ส่งต่อนะ"}}""",
            """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"run-finish","reason":"handoff","text":"ส่งต่อนะ","handoff":{"messageId":3,"to":"b"}}}""",
            """{"type":"chat-event","chatId":1,"sessionId":1,"agent":"b","event":{"type":"run-start","agent":"b","model":"m"}}""",
        ]);
        Assert.Equal(["a"], state.EarlierList.Select(bubble => bubble.Agent));
        Assert.Equal("b", state.Live?.Agent);
        Assert.Equal("↪ ส่งต่อให้ b", Assert.Single(state.NoteList).Text);
    }

    [Fact]
    public void Permission_requests_also_from_a_sub_agent_wait_until_resolved()
    {
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":1,"sessionId":0,"agent":"a","event":{"type":"agent-activity","agent":"helper","messageId":1,"event":{"type":"permission-request","request":{"id":"p1","traceId":"t","agent":"helper","tool":"write_file","risk":"write","input":{"path":"x"},"summary":"เขียนไฟล์","timeoutMs":900000,"createdAt":"x"}}}}"""));
        Assert.Equal("write_file", Assert.Single(state.PermissionList).Tool);
        state = state.Reduce(FrameParser.Parse("""{"type":"permission-resolved","requestId":"p1","decision":{"allow":true,"via":"user"}}"""));
        Assert.Empty(state.PermissionList);
    }

    [Fact]
    public void A_teammates_objection_is_shown_in_the_room_even_from_a_sub_agent()
    {
        Loc.Set("th");
        var direct = new ChatTimeline(1).Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"team-objection","taskId":7,"by":"tim","to":"mimi","reason":"ลาเกินโควตา","evidence":"ใช้ไป 12 จาก 15 วัน — ไฟล์ HR"}}"""));
        var note = Assert.Single(direct.NoteList);
        Assert.Contains("เพื่อนในทีมขอทัก", note.Text);
        Assert.Contains("ไฟล์ HR", note.Text);

        var nested = new ChatTimeline(1).Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"a","event":{"type":"agent-activity","agent":"tim","messageId":1,"event":{"type":"team-objection","taskId":7,"by":"tim","to":"mimi","reason":"ตรวจไม่ได้","evidence":""}}}"""));
        Assert.Contains("ตรวจไม่ได้", Assert.Single(nested.NoteList).Text);
    }

    [Fact]
    public void A_model_switch_is_visible_with_its_reason_and_reset_time()
    {
        Loc.Set("th");
        var state = new ChatTimeline(1).Reduce(FrameParser.Parse("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"model-switch","from":"lab/flash","to":"lab/pro","reason":"quota exhausted","code":"E-RATE-429","resetAt":2000}}"""));
        var note = Assert.Single(state.NoteList);
        Assert.Contains("สลับโมเดล", note.Text);
        Assert.Contains("lab/pro", note.Text);
        Assert.Contains("E-RATE-429", note.Text);
        Assert.Contains("quota exhausted", note.Text);
    }

    [Fact]
    public void Unknown_or_broken_frames_never_throw()
    {
        Assert.IsType<ServerFrame.Unknown>(FrameParser.Parse("not json"));
        Assert.Equal("future-thing", Assert.IsType<ServerFrame.Unknown>(FrameParser.Parse("""{"type":"future-thing","x":1}""")).Type);
        Assert.IsType<ServerFrame.Unknown>(FrameParser.Parse("""{"type":"chat-message","chatId":1}"""));
        // A server older than api 2 still sends Mimiamp commands; this app has no player and skips them.
        Assert.IsType<ServerFrame.Unknown>(FrameParser.Parse("""{"type":"mimiamp","command":{"action":"play","query":"x"}}"""));
        var welcome = Assert.IsType<ServerFrame.Welcome>(FrameParser.Parse("""{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[3],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1,"version":"0.8.1"}"""));
        Assert.Equal(1, welcome.Api);
        Assert.Equal([3L], welcome.BusyChats);
    }

    [Fact]
    public void An_echo_of_a_session_that_is_not_on_screen_keeps_the_pending_bubble()
    {
        // กำลังดู session เก่าอยู่ แล้วข้อความที่ส่งไปแล้ว echo กลับมาจาก session ล่าสุด: bubble ที่รออยู่
        // ต้องไม่หาย — เฟรมนี้เป็น echo เดียวที่มี clientId และชุดจบ turn เอาแต่คำตอบกลับมา
        var state = new ChatTimeline(1, Session: new SessionView(4, 1), Latest: false).AddPending(new PendingMessage("c-1", "สวัสดี", []));
        state = state.Reduce(FrameParser.Parse("""{"type":"chat-message","chatId":1,"sessionId":5,"message":{"id":9,"role":"user","text":"สวัสดี","createdAt":"x","clientId":"c-1"}}"""));
        Assert.Equal("c-1", Assert.Single(state.PendingList).ClientId);
        Assert.Empty(state.MessageList);
    }

    [Fact]
    public void A_full_reload_drops_a_pending_only_when_its_message_is_really_there()
    {
        var typedAt = DateTimeOffset.UtcNow.AddSeconds(-5).ToString("o");
        // คำเดิมที่มีใน log ตั้งแต่เมื่อวานไม่ใช่ข้อความที่พึ่งพิมพ์: bubble อยู่ต่อ
        var sameOldWords = new ChatTimeline(1).AddPending(new PendingMessage("c-1", "ok", [], CreatedAt: typedAt)).Reduce(FrameParser.Parse(
            $$"""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":1,"role":"user","text":"ok","createdAt":"{{DateTimeOffset.UtcNow.AddDays(-1).ToString("o")}}"}],"hasMore":false,"live":null}"""));
        Assert.Single(sameOldWords.PendingList);
        // เก็บไว้ตอนที่พิมพ์เอง: มาถึงแล้ว — bubble แทนที่ด้วยข้อความจริง
        var arrived = new ChatTimeline(1).AddPending(new PendingMessage("c-1", "ok", [], CreatedAt: typedAt)).Reduce(FrameParser.Parse(
            $$"""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":1,"role":"user","text":"ok","createdAt":"{{DateTimeOffset.UtcNow.ToString("o")}}"}],"hasMore":false,"live":null}"""));
        Assert.Empty(arrived.PendingList);
        Assert.Equal([1L], arrived.MessageList.Select(message => message.Id));
    }

    [Fact]
    public void An_aborted_answer_ends_in_a_quiet_note_like_the_web()
    {
        var state = Fold(new ChatTimeline(1, Session: new SessionView(1, 1)),
        [
            Ev("mimi", "'type':'run-start','agent':'mimi','model':'m'"),
            Ev("mimi", "'type':'run-finish','reason':'aborted','text':'ครึ่ง ๆ'"),
        ]);
        var note = Assert.Single(state.NoteList);
        Assert.Equal("ถูกสั่งหยุด", note.Text);
        Assert.False(note.Bad);
    }

    [Fact]
    public void Client_frames_have_the_shape_the_core_expects()
    {
        Assert.Equal("""{"type":"hello","role":"client","token":"t","name":"windows","client":{"platform":"windows","version":"1.0","api":1}}""", ClientFrames.Hello("t", "1.0"));
        Assert.Equal("""{"type":"presence","chatId":null,"visible":false}""", ClientFrames.Presence(null, false));
        Assert.Equal("""{"type":"chat-send","chatId":2,"text":"ไฟล์","attachments":["a"],"clientId":"c","canAsk":true,"canSide":true}""", ClientFrames.ChatSend(2, "ไฟล์", ["a"], "c"));
        Assert.Equal("""{"type":"permission-response","requestId":"p","allow":false}""", ClientFrames.PermissionResponse("p", false));
        Assert.Equal("""{"type":"chat-open","chatId":4,"sessionId":2,"afterId":9}""", ClientFrames.ChatOpen(4, 2, afterId: 9));
    }
}
