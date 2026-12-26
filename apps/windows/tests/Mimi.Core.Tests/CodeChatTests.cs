using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The conversation of one Code session in the Workspace window: what the timeline folds from the core's frames, and what the window sends back.</summary>
public class CodeChatTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    private readonly QueueDispatcher ui = new();

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        return condition();
    });

    private static string Session(long id, bool running = false) =>
        $$"""{"id":{{id}},"title":"ร้านค้า","folder":"C:/work/shop","mode":"manual","model":"","effort":"","pinned":false,"archived":false,"parentId":null,"unread":false,"running":{{(running ? "true" : "false")}},"createdAt":"2026-12-06T09:00:00Z","lastMessageAt":"2026-12-06T10:00:00Z"}""";

    private static string Message(long id, string role, string text, string extra = "") =>
        $$"""{"id":{{id}},"role":"{{role}}","agent":"code-1","text":{{JsonSerializer.Serialize(text)}},"createdAt":"2026-12-06T10:00:00Z"{{extra}}}""";

    private static CodeTimeline Fold(CodeTimeline timeline, params string[] frames) => frames.Aggregate(timeline, (state, json) => state.Reduce(FrameParser.Parse(json)));

    private static string Event(long id, string inner) => $$"""{"type":"code-event","id":{{id}},"agent":"code-1","event":{{inner}}}""";

    [Fact]
    public void A_reopened_session_shows_the_words_the_tools_and_the_replies_in_order()
    {
        var timeline = Fold(new CodeTimeline(1),
            $$"""{"type":"code-history","id":1,"session":{{Session(1)}},"messages":[{{Message(10, "user", "แก้ปุ่ม")}},{{Message(11, "assistant", "เรียบร้อย", ""","tools":[{"name":"edit_file","summary":"Edit src/button.ts"}]""")}}],"hasMore":true}""");

        Assert.True(timeline.Loaded);
        Assert.True(timeline.HasMore);
        Assert.False(timeline.Busy);
        var lines = timeline.Lines();
        Assert.Equal(3, lines.Count);
        Assert.Equal("แก้ปุ่ม", Assert.IsType<CodeLine.User>(lines[0]).Text);
        Assert.Equal("เรียบร้อย", Assert.IsType<CodeLine.Reply>(lines[1]).Text);
        var tool = Assert.IsType<CodeLine.Command>(lines[2]);
        // A core that sends no result says neither "worked" nor "failed".
        Assert.Equal(("edit_file  Edit src/button.ts", (bool?)null), (tool.Line, tool.Ok));
    }

    [Fact]
    public void The_task_list_follows_the_newest_todo_write_and_its_calls_are_not_drawn_as_commands()
    {
        var timeline = Fold(new CodeTimeline(1),
            $$"""{"type":"code-history","id":1,"session":{{Session(1)}},"messages":[],"hasMore":false}""",
            Event(1, """{"type":"tool-call","call":{"id":"t1","name":"todo_write","input":{"todos":[{"text":"อ่านโค้ด","status":"in_progress"},{"text":"รันเทสต์"}]}},"risk":"read"}"""),
            Event(1, """{"type":"tool-call","call":{"id":"t2","name":"todo_write","input":{"todos":[{"text":"อ่านโค้ด","status":"done"},{"text":"รันเทสต์","status":"in_progress"}]}},"risk":"read"}"""));
        Assert.Equal([new TodoItem("อ่านโค้ด", TodoState.Done), new TodoItem("รันเทสต์", TodoState.Running)], CodeTodos.Of(timeline.Lines()));
        Assert.All(timeline.Lines(), line => Assert.True(CodeTodos.Hides(line)));
    }

    [Fact]
    public void A_finished_task_list_leaves_when_something_else_is_asked()
    {
        var done = new CodeLine.Command("t1", "todo_write", "todo_write", true, Todos: [new TodoItem("a", TodoState.Done)]);
        var left = done with { Todos = [new TodoItem("a", TodoState.Pending)] };
        var asked = new CodeLine.User("next");
        Assert.Single(CodeTodos.Of([done]));
        Assert.Empty(CodeTodos.Of([done, asked]));
        Assert.Single(CodeTodos.Of([left, asked]));
        Assert.False(CodeTodos.Hides(done with { Ok = false }));
    }

    [Fact]
    public void A_turn_streams_in_as_text_and_commands_and_the_stored_replies_take_its_place()
    {
        var timeline = Fold(new CodeTimeline(1),
            $$"""{"type":"code-history","id":1,"session":{{Session(1)}},"messages":[],"hasMore":false}""",
            $$"""{"type":"code-message","id":1,"message":{{Message(20, "user", "รันเทสต์", ""","clientId":"c1" """)}}}""");
        timeline = timeline.AddPending(new PendingMessage("c1", "รันเทสต์", []));
        timeline = Fold(timeline, $$"""{"type":"code-message","id":1,"message":{{Message(20, "user", "รันเทสต์", ""","clientId":"c1" """)}}}""");
        Assert.Empty(timeline.PendingList);

        timeline = Fold(timeline,
            Event(1, """{"type":"run-start","agent":"code-1","model":"lab/flash"}"""),
            Event(1, """{"type":"text-delta","text":"ขอดู"}"""),
            Event(1, """{"type":"text-delta","text":"ก่อน"}"""),
            Event(1, """{"type":"tool-call","call":{"id":"t1","name":"run_shell","input":{"command":"npm test"}},"risk":"exec"}"""));
        Assert.True(timeline.Busy);
        var live = timeline.Lines().Skip(1).ToList();
        Assert.Equal("ขอดูก่อน", Assert.IsType<CodeLine.Reply>(live[0]).Text);
        var running = Assert.IsType<CodeLine.Command>(live[1]);
        Assert.Equal(("npm test", (bool?)null), (running.Line, running.Ok));

        timeline = Fold(timeline,
            Event(1, """{"type":"tool-result","result":{"callId":"t1","ok":true,"output":"12 passed"}}"""),
            Event(1, """{"type":"text-delta","text":"ผ่านหมด"}"""),
            Event(1, """{"type":"run-finish","reason":"stop","text":"ผ่านหมดแล้ว"}"""));
        Assert.False(timeline.Busy);
        var done = timeline.Lines().Skip(1).ToList();
        var command = Assert.IsType<CodeLine.Command>(done[1]);
        Assert.Equal((true, "12 passed"), (command.Ok, command.Output));
        Assert.Equal("ผ่านหมดแล้ว", Assert.IsType<CodeLine.Reply>(done[^1]).Text);

        // The stored reply replaces the streamed lines, so nothing shows twice.
        timeline = Fold(timeline, $$"""{"type":"code-turn-messages","id":1,"afterId":20,"messages":[{{Message(21, "assistant", "ผ่านหมดแล้ว", ""","tools":[{"name":"run_shell","summary":"Run npm test"}]""")}}]}""");
        var after = timeline.Lines();
        Assert.Equal(3, after.Count);
        Assert.Empty(timeline.LiveList);
        Assert.Equal("run_shell  Run npm test", Assert.IsType<CodeLine.Command>(after[2]).Line);
    }

    [Fact]
    public void A_stored_command_keeps_its_line_its_result_and_its_output()
    {
        var timeline = Fold(new CodeTimeline(1),
            $$"""{"type":"code-turn-messages","id":1,"afterId":1,"messages":[{{Message(2, "assistant", "", ""","tools":[{"id":"t1","name":"run_shell","summary":"Run npm test","input":{"command":"npm test"},"ok":false,"output":"1 failed"},{"id":"t2","name":"edit_file","summary":"Edit a.ts","input":{"path":"a.ts","old_string":"one\ntwo","new_string":"one\n2"},"ok":true,"output":"Replaced 1 occurrence"}]""")}}]}""");

        var lines = timeline.Lines().Cast<CodeLine.Command>().ToList();
        Assert.Equal(("npm test", (bool?)false, "1 failed"), (lines[0].Line, lines[0].Ok, lines[0].Output));
        Assert.Equal(("edit_file a.ts", (bool?)true), (lines[1].Line, lines[1].Ok));
        Assert.Equal(
            [new DiffLine(DiffKind.File, "a.ts"), new DiffLine(DiffKind.Same, "one"), new DiffLine(DiffKind.Removed, "two"), new DiffLine(DiffKind.Added, "2")],
            lines[1].Diff!);
    }

    [Fact]
    public void A_diff_shows_the_new_file_every_patch_and_only_the_lines_around_a_change()
    {
        static IReadOnlyList<DiffLine> Diff(string tool, object input) => CodeDiff.Of(tool, JsonSerializer.SerializeToElement(input));

        Assert.Equal([DiffKind.File, DiffKind.Added, DiffKind.Added], Diff("write_file", new { path = "n.txt", content = "a\r\nb\r\n" }).Select(line => line.Kind));
        var patched = Diff("apply_patch", new { patches = new[] { new { path = "a", old_string = "x", new_string = "y" }, new { path = "b", old_string = "q", new_string = "" } } });
        Assert.Equal(["a", "x", "y", "b", "q"], patched.Select(line => line.Text));

        var before = string.Join('\n', Enumerable.Range(1, 20).Select(n => $"line {n}"));
        var near = Diff("edit_file", new { path = "f", old_string = before, new_string = before.Replace("line 10\n", "ten\n") });
        Assert.Equal(["f", "…", "line 7", "line 8", "line 9", "line 10", "ten", "line 11", "line 12", "line 13", "…"], near.Select(line => line.Text));

        Assert.Empty(Diff("read_file", new { path = "a" }));
        Assert.Empty(Diff("edit_file", new { path = "a" }));
    }

    [Fact]
    public void A_long_block_is_cut_for_the_preview_and_a_short_one_is_left_whole()
    {
        Assert.Equal("a\nb", CodeFold.Preview("a\nb"));
        var many = string.Join('\n', Enumerable.Range(1, 40));
        Assert.Equal(string.Join('\n', Enumerable.Range(1, CodeFold.Lines)) + "\n…", CodeFold.Preview(many));
        Assert.True(CodeFold.Preview(new string('x', 5000)).Length < 1500);
    }

    [Fact]
    public void A_permission_question_stays_until_it_is_answered_and_other_sessions_are_ignored()
    {
        var ask = """{"type":"permission-request","request":{"id":"p1","tool":"write_file","risk":"write","summary":"Write a.txt","input":{"path":"a.txt"}}}""";
        var timeline = Fold(new CodeTimeline(1), Event(1, ask), Event(2, """{"type":"text-delta","text":"another session"}"""));
        Assert.Equal("p1", Assert.Single(timeline.PermissionList).Id);
        Assert.Empty(timeline.Lines());

        Assert.Empty(Fold(timeline, """{"type":"permission-resolved","requestId":"p1"}""").PermissionList);
        Assert.Empty(Fold(timeline, Event(1, """{"type":"permission-decision","requestId":"p1"}""")).PermissionList);
    }

    [Fact]
    public void A_refused_or_failed_turn_says_so_and_a_deleted_session_is_gone()
    {
        var timeline = new CodeTimeline(1).AddPending(new PendingMessage("c1", "again", []));
        var refused = Fold(timeline, """{"type":"error","message":"This session is still working. Wait for it to finish, or stop it.","requestType":"code-send"}""");
        Assert.Contains("still working", Assert.Single(refused.PendingList).Failed);

        var failed = Fold(new CodeTimeline(1), Event(1, """{"type":"run-finish","reason":"error","text":"","error":"boom","errorCode":"E-X"}"""));
        var notice = Assert.IsType<CodeLine.Notice>(Assert.Single(failed.Lines()));
        Assert.True(notice.Bad);
        Assert.Contains("[E-X]: boom", notice.Text);

        var other = Fold(new CodeTimeline(1), """{"type":"error","message":"nope","code":"E-Y","codeId":1}""");
        Assert.Contains("[E-Y] nope", Assert.IsType<CodeLine.Notice>(Assert.Single(other.Lines())).Text);
        Assert.Empty(Fold(new CodeTimeline(1), """{"type":"error","message":"nope","codeId":2}""").Lines());

        var listed = Fold(new CodeTimeline(1), $$"""{"type":"code-sessions","sessions":[{{Session(1, running: true)}}]}""");
        Assert.True(listed.Busy);
        Assert.False(listed.Gone);
        var deleted = Fold(listed, """{"type":"code-sessions","sessions":[]}""");
        Assert.True(deleted.Gone);
        Assert.False(deleted.Busy);
    }

    private async Task<(CodeChat Chat, FakeSocket Socket)> Connect()
    {
        FakeSocket? fake = null;
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        var chat = new CodeChat(session, () => "id-1");
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Until(() => session.State is SocketState.Online);
        return (chat, fake);
    }

    private static JsonElement Last(FakeSocket socket, string type)
    {
        lock (socket.Sent) return JsonDocument.Parse(socket.Sent.Last(text => JsonDocument.Parse(text).RootElement.GetProperty("type").GetString() == type)).RootElement;
    }

    [Fact]
    public async Task The_window_opens_sends_stops_and_answers_through_the_open_session_only()
    {
        var (chat, socket) = await Connect();
        Assert.False(chat.Send("nothing is open"));
        Assert.DoesNotContain("code-send", socket.SentTypes());

        chat.Open(4);
        Assert.Equal(4, Last(socket, "code-open").GetProperty("id").GetInt64());
        socket.Push($$"""{"type":"code-history","id":4,"session":{{Session(4)}},"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline is { Loaded: true });

        Assert.False(chat.Send("   "));
        Assert.True(chat.Send("  ช่วยหน่อย  "));
        var sent = Last(socket, "code-send");
        Assert.Equal(("ช่วยหน่อย", "id-1", 4L), (sent.GetProperty("text").GetString(), sent.GetProperty("clientId").GetString(), sent.GetProperty("id").GetInt64()));
        Assert.Equal("ช่วยหน่อย", Assert.IsType<CodeLine.User>(Assert.Single(chat.Timeline!.Lines())).Text);
        Assert.False(sent.TryGetProperty("style", out _), "no style chosen: none is sent");

        // The turn begins: a second message goes to the queue, not into the conversation, and Stop is sent.
        socket.Push($$"""{"type":"code-sessions","sessions":[{{Session(4, running: true)}}]}""");
        await Until(() => chat.Timeline!.Busy);
        var shown = chat.Timeline!.Lines().Count;
        Assert.True(chat.Send("more"));
        Assert.True(Last(socket, "code-send").GetProperty("queue").GetBoolean());
        Assert.Equal(shown, chat.Timeline!.Lines().Count);
        socket.Push("""{"type":"code-queue","id":4,"items":[{"id":7,"text":"more","paused":true}]}""");
        await Until(() => chat.Queue.Count == 1);
        Assert.True(chat.Queue[0].Paused);
        chat.ResumeQueue();
        Assert.Equal(4, Last(socket, "code-queue-resume").GetProperty("id").GetInt64());
        chat.CancelQueued(7);
        Assert.Equal(7, Last(socket, "code-queue-cancel").GetProperty("queueId").GetInt64());
        Assert.True(chat.ForkSend(" side "));
        Assert.Equal(("side", 4L), (Last(socket, "code-session-fork").GetProperty("text").GetString(), Last(socket, "code-session-fork").GetProperty("id").GetInt64()));
        chat.Abort();
        Assert.Equal(4, Last(socket, "code-abort").GetProperty("id").GetInt64());

        // The style the person chose goes with the next message.
        socket.Push($$"""{"type":"code-sessions","sessions":[{{Session(4)}}]}""");
        await Until(() => !chat.Timeline!.Busy);
        chat.Style = ChatStyles.Concise;
        Assert.True(chat.Send("สั้นๆ"));
        Assert.Equal("concise", Last(socket, "code-send").GetProperty("style").GetString());

        chat.Answer("p9", allow: true, scope: "session");
        var answer = Last(socket, "permission-response");
        Assert.Equal(("p9", true, "session"), (answer.GetProperty("requestId").GetString(), answer.GetProperty("allow").GetBoolean(), answer.GetProperty("scope").GetString()));

        // A frame of another session changes nothing here.
        var before = chat.Timeline;
        socket.Push(Event(5, """{"type":"text-delta","text":"x"}"""));
        socket.Push("""{"type":"pong"}""");
        await Until(() => true);
        Assert.Same(before, chat.Timeline);

        chat.Close();
        Assert.Null(chat.Timeline);
        Assert.False(chat.Send("closed"));
    }

    [Fact]
    public async Task Older_messages_are_asked_for_from_the_oldest_one_on_screen_and_join_it()
    {
        var (chat, socket) = await Connect();
        chat.Open(4);
        socket.Push($$"""{"type":"code-history","id":4,"session":{{Session(4)}},"messages":[{{Message(30, "user", "newer")}}],"hasMore":true}""");
        await Until(() => chat.Timeline is { Loaded: true });
        chat.LoadOlder();
        Assert.Equal(30, Last(socket, "code-open").GetProperty("beforeId").GetInt64());
        socket.Push($$"""{"type":"code-history","id":4,"session":{{Session(4)}},"messages":[{{Message(20, "user", "older")}}],"hasMore":false,"beforeId":30}""");
        await Until(() => chat.Timeline!.MessageList.Count == 2);
        Assert.Equal(["older", "newer"], chat.Timeline!.MessageList.Select(message => message.Text).ToArray());
        Assert.False(chat.Timeline.HasMore);
    }

    [Fact]
    public async Task The_plan_and_activity_tabs_follow_the_open_session_and_call_a_newer_plan_news()
    {
        var (chat, socket) = await Connect();
        chat.Open(4);
        Assert.Contains("code-plans", socket.SentTypes());
        Assert.Contains("code-activity", socket.SentTypes());

        // The first list is not news: the newest plan is simply shown, its text asked for.
        socket.Push("""{"type":"code-plans","id":4,"folder":"C:/plans","plans":[{"file":"shop-a-2026-12-06.md","title":"A","createdAt":"t1","updatedAt":"t1"}]}""");
        await Until(() => chat.Plans.Count == 1);
        Assert.False(chat.NewPlan);
        Assert.Equal("shop-a-2026-12-06.md", chat.PlanFile);
        Assert.Equal(("shop-a-2026-12-06.md", 4L), (Last(socket, "code-plan-read").GetProperty("file").GetString(), Last(socket, "code-plan-read").GetProperty("id").GetInt64()));
        socket.Push("""{"type":"code-plan","id":4,"file":"shop-a-2026-12-06.md","markdown":"# A\n- one"}""");
        await Until(() => chat.PlanText.Length > 0);
        Assert.Equal("C:/plans", chat.PlanFolder);

        // Another session's plan, or another file's text, changes nothing.
        socket.Push("""{"type":"code-plan","id":5,"file":"shop-a-2026-12-06.md","markdown":"other"}""");
        socket.Push("""{"type":"code-plan","id":4,"file":"somewhere-else.md","markdown":"other"}""");
        socket.Push("""{"type":"code-plans","id":5,"folder":"x","plans":[]}""");
        socket.Push("""{"type":"pong"}""");
        await Until(() => true);
        Assert.Equal("# A\n- one", chat.PlanText);
        Assert.Single(chat.Plans);

        // The agent saves a newer plan: news, and it is the one shown.
        socket.Push("""{"type":"code-plans","id":4,"folder":"C:/plans","plans":[{"file":"shop-b-2026-12-06.md","title":"B","createdAt":"t2","updatedAt":"t2"},{"file":"shop-a-2026-12-06.md","title":"A","createdAt":"t1","updatedAt":"t1"}]}""");
        await Until(() => chat.Plans.Count == 2);
        Assert.True(chat.NewPlan);
        Assert.Equal("shop-b-2026-12-06.md", chat.PlanFile);
        chat.SeenPlan();
        Assert.False(chat.NewPlan);

        // A plan the person picked stays picked when an older one is deleted; deleting the shown one falls back to the newest.
        chat.ReadPlan("shop-a-2026-12-06.md");
        chat.DeletePlan("shop-a-2026-12-06.md");
        Assert.Equal("shop-a-2026-12-06.md", Last(socket, "code-plan-delete").GetProperty("file").GetString());
        socket.Push("""{"type":"code-plans","id":4,"folder":"C:/plans","plans":[{"file":"shop-b-2026-12-06.md","title":"B","createdAt":"t2","updatedAt":"t2"}]}""");
        await Until(() => chat.Plans.Count == 1);
        Assert.Equal("shop-b-2026-12-06.md", chat.PlanFile);
        Assert.False(chat.NewPlan);

        socket.Push("""{"type":"code-activity","id":4,"items":[{"at":"2026-12-06T10:00:00Z","tool":"plan_write","risk":"write","ok":true,"durationMs":12},{"at":"2026-12-06T09:59:00Z","tool":"write_file","risk":"write","ok":false,"durationMs":3,"error":"denied","input":"Write shop-note.txt"}],"events":[{"at":"2026-12-06T10:00:30Z","kind":"mode","summary":"manual → build"},{"at":"2026-12-06T09:59:10Z","kind":"permission","summary":"write_file · Write shop-note.txt","detail":"allowed-user"}],"usage":{"tokens":12345,"costUsd":0.0421}}""");
        await Until(() => chat.Activity.Count == 2);
        Assert.Equal(("mode", "manual → build", "permission", "allowed-user"), (chat.Events[0].Kind, chat.Events[0].Summary, chat.Events[1].Kind, chat.Events[1].Detail));
        Assert.Equal("Write shop-note.txt", chat.Activity[1].Input);
        Assert.Equal((12345L, 0.0421), (chat.Usage.Tokens, chat.Usage.CostUsd));
        Assert.Equal(("plan_write", true, "write_file", false, "denied"), (chat.Activity[0].Tool, chat.Activity[0].Ok, chat.Activity[1].Tool, chat.Activity[1].Ok, chat.Activity[1].Error));

        // Closing forgets all of it.
        chat.Close();
        Assert.Empty(chat.Plans);
        Assert.Null(chat.PlanFile);
        Assert.Empty(chat.Activity);
        Assert.Empty(chat.Events);
        Assert.Equal(0L, chat.Usage.Tokens);
    }

    [Fact]
    public async Task The_text_the_model_was_given_comes_when_asked_for_and_an_older_core_is_told_apart()
    {
        var (chat, socket) = await Connect();
        chat.Open(4);
        Assert.DoesNotContain("code-context", socket.SentTypes());
        chat.AskRawContext();
        Assert.Equal(4L, Last(socket, "code-context").GetProperty("id").GetInt64());

        // A core that does not know the question answers with an error: the page says so instead of waiting.
        socket.Push("""{"type":"error","message":"Unknown message type","code":"E-PROTOCOL","requestType":"code-context"}""");
        await Until(() => chat.RawContextMissing);

        chat.AskRawContext();
        Assert.False(chat.RawContextMissing);
        socket.Push("""{"type":"code-context","id":9,"context":{"source":"sent","at":null,"model":"other","blocks":[]}}""");
        socket.Push("""{"type":"code-context","id":4,"context":{"source":"sent","at":"2026-12-23T10:00:00Z","model":"free","blocks":[{"kind":"system","text":"You are","tokens":2},{"kind":"tool-result","name":"read_file","text":"abc","tokens":1,"cutChars":70}]}}""");
        await Until(() => chat.RawContext is not null);
        Assert.Equal(("sent", "free", 2), (chat.RawContext!.Source, chat.RawContext.Model, chat.RawContext.BlockList.Count));
        Assert.Equal(("read_file", 70L), (chat.RawContext.BlockList[1].Name, chat.RawContext.BlockList[1].CutChars));
        Assert.Equal("===== system =====\nYou are\n\n===== tool-result read_file =====\nabc", chat.RawContext.AsText());

        // Another session starts without it.
        chat.Open(5);
        Assert.Null(chat.RawContext);
    }

    [Fact]
    public async Task The_tasks_tab_lists_the_background_commands_shows_one_output_and_asks_to_stop()
    {
        var (chat, socket) = await Connect();
        chat.Open(4);
        Assert.Contains("code-tasks", socket.SentTypes());

        socket.Push("""{"type":"code-tasks","id":4,"items":[{"pid":711,"running":true,"startedAt":"2026-12-06T10:00:00Z","cwd":"C:/shop","command":"npm run dev"},{"pid":700,"running":false,"exitCode":1,"startedAt":"2026-12-06T09:00:00Z","cwd":"C:/shop","command":"npm test"}]}""");
        await Until(() => chat.Tasks.Count == 2);
        Assert.Equal((711L, true, null, "npm run dev"), (chat.Tasks[0].Pid, chat.Tasks[0].Running, chat.Tasks[0].ExitCode, chat.Tasks[0].Command));
        Assert.Equal((false, 1L), (chat.Tasks[1].Running, chat.Tasks[1].ExitCode));

        // Another session's list changes nothing.
        socket.Push("""{"type":"code-tasks","id":9,"items":[]}""");
        socket.Push("""{"type":"code-activity","id":4,"items":[],"usage":{"tokens":1,"costUsd":0}}""");
        await Until(() => chat.Usage.Tokens == 1);
        Assert.Equal(2, chat.Tasks.Count);

        chat.ReadTask(711);
        Assert.Equal(711L, chat.TaskPid);
        Assert.Equal(711L, Last(socket, "code-task-output").GetProperty("pid").GetInt64());
        socket.Push("""{"type":"code-task-output","id":4,"pid":711,"text":"ready on 3000"}""");
        await Until(() => chat.TaskOutput.Length > 0);
        socket.Push("""{"type":"code-task-output","id":4,"pid":700,"text":"not the shown one"}""");
        socket.Push("""{"type":"code-activity","id":4,"items":[],"usage":{"tokens":2,"costUsd":0}}""");
        await Until(() => chat.Usage.Tokens == 2);
        Assert.Equal("ready on 3000", chat.TaskOutput);

        chat.StopTask(711);
        Assert.Equal((4L, 711L), (Last(socket, "code-task-stop").GetProperty("id").GetInt64(), Last(socket, "code-task-stop").GetProperty("pid").GetInt64()));

        // A turn that ended asks again (a server may have started); a command gone from the list closes its output.
        var asked = socket.SentTypes().Count(type => type == "code-tasks");
        socket.Push("""{"type":"code-turn-messages","id":4,"afterId":1,"messages":[]}""");
        await Until(() => socket.SentTypes().Count(type => type == "code-tasks") > asked);
        socket.Push("""{"type":"code-tasks","id":4,"items":[{"pid":700,"running":false,"exitCode":1,"startedAt":"2026-12-06T09:00:00Z","cwd":"C:/shop","command":"npm test"}]}""");
        await Until(() => chat.Tasks.Count == 1);
        Assert.Null(chat.TaskPid);
        Assert.Equal("", chat.TaskOutput);

        chat.Close();
        Assert.Empty(chat.Tasks);
    }

    [Fact]
    public void A_plans_markdown_becomes_headings_lists_code_and_paragraphs()
    {
        var blocks = MarkdownBlocks.Parse("""
# Goal
Fix the
button.

## Steps
1. Read `a.ts`
2. Edit
  - nested
* star

```ts
const x = 1;

let y;
```
---
**bold** line
```
never closed
""");
        Assert.Equal(
            [
                "H1:Goal", "P:Fix the button.", "H2:Steps", "I:1.:Read `a.ts`:0", "I:2.:Edit:0", "I:•:nested:1", "I:•:star:0",
                "C:const x = 1;\n\nlet y;", "R", "P:**bold** line", "C:never closed",
            ],
            blocks.Select(block => block switch
            {
                MarkdownBlock.Heading heading => $"H{heading.Level}:{heading.Text}",
                MarkdownBlock.Paragraph paragraph => $"P:{paragraph.Text}",
                MarkdownBlock.Item item => $"I:{item.Marker}:{item.Text}:{item.Depth}",
                MarkdownBlock.Code code => $"C:{code.Text}",
                _ => "R",
            }).ToArray());
        Assert.Empty(MarkdownBlocks.Parse(""));
        Assert.Equal("P:#hashtag", Assert.IsType<MarkdownBlock.Paragraph>(MarkdownBlocks.Parse("#hashtag")[0]) is { } p ? $"P:{p.Text}" : "");
    }
}
