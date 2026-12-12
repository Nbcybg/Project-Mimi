using System.Text.RegularExpressions;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>The rest of the 2026-11-29 bug hunt: notes, consent boxes, the small ones, and what a screen reader hears.</summary>
public class RemainingFixesTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"Mimi"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    private readonly QueueDispatcher ui = new();
    private FakeSocket? fake;
    private MimiSession session = null!;

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        return condition();
    }, 5000);

    private async Task Online()
    {
        session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", false, 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Until(() => session.State is SocketState.Online);
    }

    private async Task<ChatViewModel> Open()
    {
        await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        fake!.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false,"live":null}""");
        await Until(() => chat.Timeline.Loaded);
        return chat;
    }

    private static string UserMessage(long id, string text, string? clientId = null) =>
        $$$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{"id":{{{id}}},"role":"user","agent":"","text":"{{{text}}}","createdAt":"2026-11-29T10:0{{{id}}}:00Z","clientId":"{{{clientId ?? "other"}}}"}}""";

    [Fact]
    public async Task A_note_stays_where_it_happened_when_the_talk_goes_on()
    {
        var chat = await Open();
        fake!.Push(UserMessage(1, "first"));
        fake.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        fake.Push("""{"type":"busy","chatId":1,"done":true}""");
        await Until(() => chat.Items.OfType<NoteItem>().Any());
        Assert.IsType<NoteItem>(chat.Items[^1]);
        // The stored answer of that turn joins above the note; the next question below it.
        fake.Push("""{"type":"chat-turn-messages","chatId":1,"sessionId":1,"afterId":1,"messages":[{"id":2,"role":"assistant","agent":"mimi","text":"half","createdAt":"2026-11-29T10:02:00Z"}]}""");
        fake.Push(UserMessage(3, "second"));
        await Until(() => chat.Timeline.MessageList.Count == 3);
        Assert.Equal(["m:1", "m:2", "n:0", "m:3"], chat.Items.Select(item => item.Key));
    }

    [Fact]
    public async Task A_message_refused_while_another_chat_is_open_keeps_its_words_and_says_why()
    {
        var chat = await Open();
        chat.Draft = "do not lose me";
        chat.Send();
        var clientId = System.Text.Json.JsonDocument.Parse(fake!.Sent.Last(text => text.Contains("chat-send"))).RootElement.GetProperty("clientId").GetString()!;
        chat.Open(2);
        Assert.Empty(chat.Items);
        fake.Push($$"""{"type":"error","message":"too long","code":"E-SIZE","clientId":"{{clientId}}"}""");
        await Task.Delay(200);
        ui.Pump();
        chat.Open(1);
        var row = Assert.Single(chat.Timeline.PendingList);
        Assert.Equal("do not lose me", row.Text);
        Assert.Equal("[E-SIZE] too long", row.Failed);
    }

    [Fact]
    public async Task A_message_stored_while_another_chat_is_open_does_not_wait_forever()
    {
        var chat = await Open();
        chat.Draft = "arrives";
        chat.Send();
        var clientId = System.Text.Json.JsonDocument.Parse(fake!.Sent.Last(text => text.Contains("chat-send"))).RootElement.GetProperty("clientId").GetString()!;
        chat.Close();
        fake.Push(UserMessage(1, "arrives", clientId));
        await Task.Delay(200);
        ui.Pump();
        chat.Open(1);
        Assert.Empty(chat.Timeline.PendingList);
    }

    // ---------- the PC agent's consent boxes ----------

    private static ConsentRequest Question(string id) => new(id, "write_file", "write", id);

    [Fact]
    public void One_consent_box_at_a_time_in_the_order_they_came()
    {
        var shown = new List<string>();
        var answers = new List<(string, bool)>();
        var open = 0;
        ConsentQueue queue = null!;
        queue = new ConsentQueue(request =>
        {
            Assert.Equal(1, ++open);
            shown.Add(request.Id);
            if (request.Id == "a") queue.Add(Question("b")); // arrives while the box is up (the box pumps messages)
            open--;
            return request.Id == "a";
        }, () => Assert.Fail("nothing to dismiss"), (id, said) => answers.Add((id, said.Allow)));
        queue.Add(Question("a"));
        Assert.Equal(["a", "b"], shown);
        Assert.Equal([("a", true), ("b", false)], answers);
    }

    [Fact]
    public void Only_the_question_on_screen_is_dismissed_when_the_agent_gives_up()
    {
        var shown = new List<string>();
        var answers = new List<string>();
        var dismissed = 0;
        ConsentQueue queue = null!;
        queue = new ConsentQueue(request =>
        {
            shown.Add(request.Id);
            if (request.Id != "a") return true;
            queue.Add(Question("b"));
            queue.Add(Question("c"));
            queue.Cancel("b"); // waiting its turn: the box on screen is a's and must stay
            Assert.Equal(0, dismissed);
            return true;
        }, () => dismissed++, (id, _) => answers.Add(id));
        queue.Add(Question("a"));
        Assert.Equal(["a", "c"], shown);
        Assert.Equal(["a", "c"], answers);

        var gone = new ConsentQueue(request =>
        {
            queue.Cancel("unrelated");
            return false;
        }, () => dismissed++, (id, _) => answers.Add(id));
        ConsentQueue own = null!;
        own = new ConsentQueue(request =>
        {
            own.Cancel(request.Id);
            return false;
        }, () => dismissed++, (id, _) => answers.Add(id));
        own.Add(Question("d"));
        Assert.Equal(1, dismissed);
        Assert.DoesNotContain("d", answers); // the agent stopped waiting: nothing is sent
    }

    [Fact]
    public void A_box_that_cannot_be_shown_is_a_no_and_the_next_still_comes()
    {
        var answers = new List<(string, bool)>();
        var queue = new ConsentQueue(request => request.Id == "a" ? throw new InvalidOperationException("no box") : true, () => { }, (id, said) => answers.Add((id, said.Allow)));
        queue.Add(Question("a"));
        queue.Add(Question("b"));
        Assert.Equal([("a", false), ("b", true)], answers);
    }

    [Fact]
    public void The_do_not_ask_again_offer_and_list_are_read_from_the_agents_lines()
    {
        var asked = PcAgentHost.ParseConsent("""@@mimi-consent@@{"id":"a","tool":"run_shell","risk":"shell","summary":"Run: x","remember":{"kind":"command","target":"C:\\w"}}""")!;
        Assert.Equal(new ConsentRemember("command", "C:\\w"), asked.Remember);
        Assert.Null(PcAgentHost.ParseConsent("""@@mimi-consent@@{"id":"b","remember":{"kind":"power","target":"x"}}""")!.Remember);
        Assert.Null(PcAgentHost.ParseConsent("""@@mimi-consent@@{"id":"c","remember":true}""")!.Remember);
        var list = PcAgentHost.ParseRemembered("""@@mimi-remembered@@[{"id":"1","kind":"file","target":"C:\\w\\a.md"},{"kind":"file"}]""")!;
        Assert.Equal([new PcRemembered("1", "file", "C:\\w\\a.md")], list);
        Assert.Null(PcAgentHost.ParseRemembered("@@mimi-jobs@@[]"));
    }

    // ---------- the small ones ----------

    [Fact]
    public async Task A_token_typed_on_a_Thai_keyboard_is_said_to_be_that()
    {
        var connect = new ConnectViewModel(new MimiApi(new HttpClient(), () => null, () => null)) { Step = ConnectStep.Token, Token = "ๆไำพ-token" };
        var signedIn = false;
        connect.Done += _ => signedIn = true;
        await connect.SignIn();
        Assert.False(signedIn);
        Assert.Contains("แป้นพิมพ์", connect.Error);
    }

    [Theory]
    [InlineData("[pc-agent] connected to ws://x/ws", true)]
    [InlineData("[pc-agent] disconnected (1006); retrying", false)]
    [InlineData("tool ran", false)]
    public void The_agent_is_known_to_be_connected_in_any_language(string line, bool connected)
    {
        Loc.Set("en");
        try
        {
            Assert.Equal(connected, PcAgentHost.IsConnected(line));
        }
        finally
        {
            Loc.Set("th");
        }
    }

    [Fact]
    public void A_config_with_values_of_the_wrong_kind_still_opens()
    {
        var file = Path.Combine(Path.GetTempPath(), $"mimi-config-{Guid.NewGuid():n}.json");
        File.WriteAllText(file, """{"server":12,"windows":{"theme":5,"workspaceRoot":{"a":1},"workspaceBrowser":[1],"textSize":"big"}}""");
        try
        {
            var config = AppConfig.Read(file, Path.GetTempPath());
            Assert.Equal(("", "light", "", "firefox"), (config.Server, config.Theme, config.WorkspaceRoot, config.WorkspaceBrowser));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_search_with_no_answer_can_be_asked_again_and_an_answered_one_is_not()
    {
        await Online();
        var search = new SearchViewModel(session) { Query = "word" };
        int Asked()
        {
            lock (fake!.Sent) return fake.Sent.Count(text => text.Contains("\"type\":\"search\""));
        }
        search.Run();
        search.Run();
        await Wait.Until(() => Asked() == 2);
        fake!.Push("""{"type":"search-results","query":"word","hits":[]}""");
        await Until(() => search.Status.Contains("word"));
        search.Run();
        await Task.Delay(200);
        Assert.Equal(2, Asked());
    }

    [Theory]
    [InlineData("mimi", "M")]
    [InlineData("มิมิ", "ม")]
    [InlineData("เลขา", "ล")]
    [InlineData("🌸 Sakura", "🌸")]
    [InlineData("  ", "?")]
    [InlineData(null, "?")]
    public void An_avatars_letter_is_a_whole_character(string? name, string letter) => Assert.Equal(letter, MessageFormat.Initial(name));

    [Fact]
    public void A_mention_may_follow_a_Thai_word_but_not_make_one_of_an_address()
    {
        const string thai = "ช่วยหน่อย@mi";
        Assert.Equal((thai.Length - 2, "mi"), Mentions.At(thai, thai.Length));
        Assert.Null(Mentions.At("mail@mi", 7));
    }

    // ---------- what is read aloud, and the languages ----------

    [Fact]
    public void A_screen_reader_hears_words_not_the_fields_of_a_record()
    {
        object[] rows =
        [
            new MessageItem("m:1", 1, true, "คุณ", "สวัสดี", null, [], "", "10:00", null),
            new PendingItem("p:1", "sending", "", "กำลังส่ง…", false),
            new LiveItem("live:0", "Mimi", ["hello"], null, false, 1),
            new NoteItem("n:0", "stopped", false),
            new TaskItem("task:1", "1", "tidy files", "running", "", "", false, false, false, false),
            new PermissionItem("perm:1", new PermissionRequest("1", "write_file"), "Mimi", ""),
            new ChatRow(1, "Mimi", "hi", "10:00", true, false, false, null, "M"),
            new AgentChoice("mimi", "Mimi", "helper"),
            new InboxRow(1, "·", "Reminder", "now", "10:00", true, null),
            new SearchRow(1, 1, 1, "Mimi", [("found", true)], "10:00"),
        ];
        foreach (var row in rows)
        {
            var said = row.ToString()!;
            Assert.DoesNotContain(" = ", said);
            Assert.DoesNotContain("Item {", said);
            Assert.NotEmpty(said.Trim());
        }
        Assert.Equal("คุณ: สวัสดี 10:00", rows[0].ToString());
    }

    [Fact]
    public async Task The_chats_own_messages_have_no_Thai_left_in_English()
    {
        var chat = await Open();
        Loc.Set("en");
        try
        {
            var said = new List<string> { chat.RewindProblem(99)!, chat.PinLabel };
            fake!.Push(UserMessage(1, "hi"));
            await Until(() => chat.Timeline.MessageList.Count == 1);
            chat.Forward(1, 2);
            said.Add(chat.Info);
            fake.Push("""{"type":"rewound","chatId":1,"sessionId":1,"text":"hi","restored":["a.txt"],"skipped":["b.txt"]}""");
            await Until(() => chat.Error.Contains("b.txt"));
            said.AddRange([chat.Info, chat.Error]);
            Assert.All(said, line => Assert.False(Regex.IsMatch(line, @"\p{IsThai}"), line));
        }
        finally
        {
            Loc.Set("th");
        }
    }

    [Fact]
    public async Task The_first_job_cards_wait_until_the_core_says_there_is_no_chat()
    {
        await Online();
        var list = new ChatListViewModel(session);
        list.Refresh();
        Assert.False(list.ShowJobs); // connected, but the list has not come
        Assert.True(list.HasEmptyNote);

        fake!.Push("""{"type":"chats","chats":[]}""");
        await Until(() => list.ShowJobs);
        Assert.False(list.HasEmptyNote);

        list.ShowGroups();
        Assert.False(list.ShowJobs);
        Assert.Contains("กลุ่ม", list.EmptyNote);
        list.ShowDirect();

        fake.Close(1006);
        await Until(() => !list.ShowJobs);
        Assert.True(list.HasEmptyNote);
    }
}
