using System.Text.Json;
using Mimi.Core.Desktop;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The coding sessions of the Workspace window: the board that follows the core's list and the rows of the list.</summary>
public class CodeSessionTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    private readonly QueueDispatcher ui = new();

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        return condition();
    });

    private static CodeSessionView S(long id, string folder, string title = "", string last = "2026-12-06T10:00:00Z", bool pinned = false, bool archived = false, long? parent = null, bool unread = false, string mode = "build", string model = "", bool running = false, bool waiting = false) =>
        new(id, title, folder, mode, model, "", pinned, archived, parent, unread, "2026-12-06T09:00:00Z", last, running, waiting);

    private static string[] Lines(IEnumerable<CodeSessionRow> rows) => rows.Select(row => row.IsHeader ? $"# {row.Header}" : $"{new string(' ', row.Depth * 2)}{row.Session!.Id}").ToArray();

    [Fact]
    public void Rows_group_by_folder_newest_group_first_pinned_first_and_nest_children()
    {
        var all = new[]
        {
            S(1, "C:/work/shop", last: "2026-12-06T10:00:00Z"),
            S(2, "C:/work/shop", last: "2026-12-06T12:00:00Z"),
            S(3, "C:\\work\\shop\\", last: "2026-12-06T11:00:00Z", pinned: true), // the same folder, written another way
            S(4, "C:/work/blog", last: "2026-12-06T13:00:00Z"),
            S(5, "C:/work/shop", last: "2026-12-06T14:00:00Z", parent: 1),
            S(6, "C:/work/shop", last: "2026-12-06T15:00:00Z", parent: 5),
            S(7, "C:/work/blog", last: "2026-12-01T00:00:00Z", archived: true),
        };
        // blog's newest is 13:00, shop's 15:00: shop first. Pinned (3) leads its group, then newest (2, 1) with 1's children under it.
        Assert.Equal(["# shop", "3", "2", "1", "  5", "    6", "# blog", "4"], Lines(CodeSessionRows.Build(all)));
        // The archived view shows only archived ones; one group means no heading.
        Assert.Equal(["# blog", "7"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Archived: true))));
    }

    [Fact]
    public void A_nested_session_whose_parent_is_hidden_or_in_another_folder_stands_at_the_top()
    {
        var all = new[] { S(1, "/a", archived: true), S(2, "/a", parent: 1), S(3, "/b", parent: 2, last: "2026-12-06T11:00:00Z") };
        Assert.Equal(["# b", "3", "# a", "2"], Lines(CodeSessionRows.Build(all)));
    }

    [Fact]
    public void A_loop_in_the_data_does_not_hang_the_list()
    {
        var loop = new[] { S(1, "/a", parent: 2), S(2, "/a", parent: 1) };
        var rows = CodeSessionRows.Build(loop);
        Assert.True(rows.Count <= 2);
    }

    [Fact]
    public void Two_folders_with_the_same_name_are_told_apart_by_the_path_above_them()
    {
        var all = new[] { S(1, "/work/a/app", last: "2026-12-06T11:00:00Z"), S(2, "/work/b/app"), S(3, "/work/blog", last: "2026-12-01T00:00:00Z") };
        Assert.Equal(["# a/app", "1", "# b/app", "2", "# blog", "3"], Lines(CodeSessionRows.Build(all)));
    }

    [Fact]
    public void The_filter_searches_title_and_folder_by_every_word_and_combines_with_the_others()
    {
        var all = new[]
        {
            S(1, "/work/shop", "ตะกร้า checkout", unread: true),
            S(2, "/work/shop", "Login page", mode: "plan"),
            S(3, "/work/blog", "checkout of the blog", unread: true),
        };
        Assert.Equal(["# blog", "3", "# shop", "1"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Text: "CHECKOUT"))));
        Assert.Equal(["# shop", "1"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Text: "checkout shop"))));
        Assert.Equal(["2"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Mode: "plan"))).Where(line => !line.StartsWith('#')).ToArray());
        Assert.Equal(["# blog", "3"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(UnreadOnly: true, Folder: "/work/blog/"))));
        Assert.Empty(CodeSessionRows.Build(all, new CodeSessionFilter(Text: "nothing like this")));
        Assert.True(new CodeSessionFilter().IsDefault);
        Assert.False(new CodeSessionFilter(Text: " x ").IsDefault);
        Assert.True(new CodeSessionFilter(Text: "   ").IsDefault);
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static string Heading(string key) => key switch
    {
        "today" => Loc.T("workspace.group_today"),
        "yesterday" => Loc.T("workspace.group_yesterday"),
        "week" => Loc.T("workspace.group_week"),
        "older" => Loc.T("workspace.group_older"),
        "waiting" => Loc.T("workspace.group_waiting"),
        "working" => Loc.T("workspace.group_working"),
        "unread" => Loc.T("workspace.group_unread"),
        _ => Loc.T("workspace.group_done"),
    };

    [Fact]
    public void Working_and_model_filters_hold_with_the_others()
    {
        var all = new[]
        {
            S(1, "/a", running: true, model: "lab/flash"),
            S(2, "/a", model: "lab/pro"),
            S(3, "/b", running: true, model: "lab/pro", unread: true),
        };
        Assert.Equal(["1", "3"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(RunningOnly: true), now: Noon)).Where(line => !line.StartsWith('#')).Order().ToArray());
        Assert.Equal(["3"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(RunningOnly: true, Model: "lab/pro"), now: Noon)).Where(line => !line.StartsWith('#')).ToArray());
        Assert.Equal(["2", "3"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Model: "lab/pro"), now: Noon)).Where(line => !line.StartsWith('#')).Order().ToArray());
    }

    [Fact]
    public void The_time_filter_counts_whole_days_in_the_clock_of_now()
    {
        var all = new[]
        {
            S(1, "/a", last: "2026-12-06T01:00:00Z"),
            S(2, "/a", last: "2026-12-05T23:00:00Z"),
            S(3, "/a", last: "2026-11-29T12:00:00Z"),
            S(4, "/a", last: "2026-11-28T12:00:00Z"),
            S(5, "/a", last: "2026-11-06T12:00:00Z"),
            S(6, "/a", last: "2026-11-05T12:00:00Z"),
            S(7, "/a", last: "not a date"),
        };
        string[] Ids(SessionAge within) => Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Within: within), now: Noon)).Where(line => !line.StartsWith('#')).Order().ToArray();
        Assert.Equal(["1"], Ids(SessionAge.Today));
        Assert.Equal(["1", "2", "3"], Ids(SessionAge.Week));
        Assert.Equal(["1", "2", "3", "4", "5"], Ids(SessionAge.Month));
        Assert.Equal(7, Ids(SessionAge.Any).Length);
    }

    [Fact]
    public void Grouping_by_time_uses_a_fixed_order_and_always_shows_headings()
    {
        var all = new[]
        {
            S(1, "/a", last: "2026-11-01T12:00:00Z"),
            S(2, "/b", last: "2026-12-06T08:00:00Z"),
            S(3, "/a", last: "2026-12-05T08:00:00Z"),
            S(4, "/a", last: "2026-12-02T08:00:00Z", pinned: true),
            S(5, "/a", last: "2026-12-02T09:00:00Z"),
            S(6, "/a", last: "2026-12-06T09:00:00Z", parent: 2),
        };
        var rows = CodeSessionRows.Build(all, grouping: SessionGrouping.Time, now: Noon);
        Assert.Equal([$"# {Heading("today")}", "2", "  6", $"# {Heading("yesterday")}", "3", $"# {Heading("week")}", "4", "5", $"# {Heading("older")}", "1"], Lines(rows));

        // A single group still has its heading, and an empty group has none.
        var one = CodeSessionRows.Build(new[] { S(1, "/a", last: "2026-12-06T08:00:00Z") }, grouping: SessionGrouping.Time, now: Noon);
        Assert.Equal([$"# {Heading("today")}", "1"], Lines(one));
        Assert.Empty(CodeSessionRows.Build([], grouping: SessionGrouping.Time, now: Noon));
    }

    [Fact]
    public void Grouping_by_status_puts_waiting_first_then_working_then_unread_then_done()
    {
        var all = new[]
        {
            S(1, "/a", last: "2026-12-06T10:00:00Z"),
            S(2, "/a", last: "2026-12-06T09:00:00Z", unread: true),
            S(3, "/b", last: "2026-12-01T09:00:00Z", running: true, unread: true),
            S(4, "/b", last: "2026-11-30T09:00:00Z", running: true, waiting: true),
        };
        Assert.Equal([$"# {Heading("waiting")}", "4", $"# {Heading("working")}", "3", $"# {Heading("unread")}", "2", $"# {Heading("done")}", "1"], Lines(CodeSessionRows.Build(all, grouping: SessionGrouping.Status, now: Noon)));
        Assert.Equal("waiting", CodeSessionRows.StatusBucket(all[3]));
        Assert.Equal("working", CodeSessionRows.StatusBucket(all[2]));
        Assert.Equal("unread", CodeSessionRows.StatusBucket(all[1]));
        Assert.Equal("done", CodeSessionRows.StatusBucket(all[0]));
    }

    [Fact]
    public void The_age_is_short_and_falls_back_to_the_date_after_a_week()
    {
        string At(string iso) => CodeSessionRows.Age(iso, Noon);
        Assert.Equal(Loc.T("workspace.age_now"), At("2026-12-06T11:59:30Z"));
        Assert.Equal(Loc.T("workspace.age_minutes", ("n", 5)), At("2026-12-06T11:55:00Z"));
        Assert.Equal(Loc.T("workspace.age_hours", ("n", 3)), At("2026-12-06T09:00:00Z"));
        Assert.Equal(Loc.T("workspace.age_days", ("n", 2)), At("2026-12-04T11:00:00Z"));
        Assert.Equal("01/11/26", At("2026-11-01T12:00:00Z"));
        Assert.Equal("", At("garbage"));
        Assert.Equal("", At(""));
    }

    [Fact]
    public void The_folder_list_has_one_entry_per_folder_with_names_that_tell_them_apart()
    {
        var all = new[] { S(1, "C:/work/shop"), S(2, "C:\\work\\shop\\"), S(3, "/work/a/app"), S(4, "/work/b/app"), S(5, "") };
        var folders = CodeSessionRows.Folders(all);
        Assert.Equal(3, folders.Count);
        Assert.Contains(folders, entry => entry.Name == "shop");
        Assert.Contains(folders, entry => entry.Name == "a/app");
        Assert.Contains(folders, entry => entry.Name == "b/app");
        Assert.Empty(CodeSessionRows.Folders([]));
    }

    [Fact]
    public void Quick_choices_replace_each_other_and_keep_the_words_and_details()
    {
        var filter = new CodeSessionFilter(Text: "shop", Mode: "plan", Within: SessionAge.Week).With(SessionQuick.Working);
        Assert.Equal((SessionQuick.Working, "shop", "plan", SessionAge.Week), (filter.Quick, filter.Text, filter.Mode, filter.Within));
        var archived = filter.With(SessionQuick.Archived);
        Assert.True(archived.Archived);
        Assert.False(archived.RunningOnly);
        Assert.Equal(SessionQuick.Unread, archived.With(SessionQuick.Unread).Quick);
        Assert.True(archived.With(SessionQuick.All).Quick == SessionQuick.All && !archived.With(SessionQuick.All).Archived);
        Assert.True(filter.HasDetails);
        var cleared = filter.ClearDetails();
        Assert.False(cleared.HasDetails);
        Assert.Equal((SessionQuick.Working, "shop"), (cleared.Quick, cleared.Text));
        Assert.False(new CodeSessionFilter(Text: "x", UnreadOnly: true).HasDetails);
    }

    [Fact]
    public void The_list_choices_are_kept_in_the_layout_and_bad_values_fall_back()
    {
        var state = new WorkspaceLayoutState { SessionGrouping = SessionChoices.Id(SessionGrouping.Status), SessionQuick = SessionChoices.Id(SessionQuick.Unread) };
        var back = WorkspaceLayoutState.FromJson(state.ToJson());
        Assert.Equal(("status", "unread"), (back.SessionGrouping, back.SessionQuick));
        Assert.Equal(("status", "unread"), (state.Clone().SessionGrouping, state.Clone().SessionQuick));

        var bad = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"sessionGrouping":"sideways","sessionQuick":42}"""));
        Assert.Equal(("folder", "all"), (bad.SessionGrouping, bad.SessionQuick));
        var missing = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("{}"));
        Assert.Equal(("folder", "all"), (missing.SessionGrouping, missing.SessionQuick));
        foreach (var grouping in Enum.GetValues<SessionGrouping>()) Assert.Equal(grouping, SessionChoices.Grouping(SessionChoices.Id(grouping)));
        foreach (var quick in Enum.GetValues<SessionQuick>()) Assert.Equal(quick, SessionChoices.Quick(SessionChoices.Id(quick)));
    }

    private async Task<(MimiSession Session, FakeSocket Socket, CodeSessionBoard Board)> Connect()
    {
        FakeSocket? fake = null;
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        var board = new CodeSessionBoard(session);
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Until(() => session.State is SocketState.Online);
        return (session, fake, board);
    }

    private static JsonElement Last(FakeSocket socket, string type)
    {
        lock (socket.Sent) return JsonDocument.Parse(socket.Sent.Last(text => JsonDocument.Parse(text).RootElement.GetProperty("type").GetString() == type)).RootElement;
    }

    [Fact]
    public async Task The_board_asks_for_the_list_when_it_signs_in_and_follows_what_the_core_sends()
    {
        var (_, socket, board) = await Connect();
        await Until(() => socket.SentTypes().Contains("code-sessions-list"));
        Assert.False(board.Loaded);

        var changes = 0;
        board.Changed += () => changes++;
        socket.Push("""{"type":"code-sessions","sessions":[{"id":3,"title":"ร้านค้า","folder":"C:/work/shop","mode":"plan","model":"lab/flash","effort":"high","pinned":true,"archived":false,"parentId":null,"unread":true,"createdAt":"2026-12-06T09:00:00Z","lastMessageAt":"2026-12-06T10:00:00Z"}]}""");
        await Until(() => board.Loaded);
        var session = Assert.Single(board.Sessions);
        Assert.Equal((3L, "ร้านค้า", "C:/work/shop", "plan", "lab/flash", "high", true, false, null, true), (session.Id, session.Title, session.Folder, session.Mode, session.Model, session.Effort, session.Pinned, session.Archived, session.ParentId, session.Unread));
        Assert.Same(session, board.Get(3));
        Assert.Null(board.Get(4));
        Assert.Equal(1, changes);

        CodeSessionView? made = null;
        board.Created += view => made = view;
        socket.Push("""{"type":"code-session","session":{"id":9,"folder":"C:/work/new"}}""");
        await Until(() => made is not null);
        Assert.Equal(("C:/work/new", "build", ""), (made!.Folder, made.Mode, made.Title));
    }

    [Fact]
    public async Task The_board_sends_one_request_per_change_and_unnesting_sends_an_explicit_null()
    {
        var (_, socket, board) = await Connect();

        board.Create("C:/work/shop", title: "ใหม่", mode: "plan");
        var create = Last(socket, "code-session-create");
        Assert.Equal(("C:/work/shop", "ใหม่", "plan"), (create.GetProperty("folder").GetString(), create.GetProperty("title").GetString(), create.GetProperty("mode").GetString()));
        Assert.False(create.TryGetProperty("model", out _), "what was not given is not sent");

        board.Fork(3);
        Assert.Equal(3L, Last(socket, "code-session-fork").GetProperty("id").GetInt64());

        board.Pin(3, true);
        var pin = Last(socket, "code-session-update");
        Assert.Equal((3L, true), (pin.GetProperty("id").GetInt64(), pin.GetProperty("pinned").GetBoolean()));
        Assert.False(pin.TryGetProperty("title", out _) || pin.TryGetProperty("parentId", out _));

        board.Nest(3, 1);
        Assert.Equal(1L, Last(socket, "code-session-update").GetProperty("parentId").GetInt64());
        board.Nest(3, null);
        var unnest = Last(socket, "code-session-update").GetProperty("parentId");
        Assert.Equal(JsonValueKind.Null, unnest.ValueKind);

        board.Rename(3, "ชื่อใหม่");
        board.SetMode(3, "manual");
        board.SetEffort(3, "low");
        board.MarkRead(3);
        var read = Last(socket, "code-session-update");
        Assert.True(read.GetProperty("read").GetBoolean());
        board.Archive(3, true);
        Assert.True(Last(socket, "code-session-update").GetProperty("archived").GetBoolean());
        board.Delete(3);
        Assert.Equal(3L, Last(socket, "code-session-delete").GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task The_board_forgets_the_list_when_the_connection_ends()
    {
        var (session, socket, board) = await Connect();
        socket.Push("""{"type":"code-sessions","sessions":[{"id":1,"folder":"/a"}]}""");
        await Until(() => board.Loaded);
        session.End();
        await Until(() => !board.Loaded);
        Assert.Empty(board.Sessions);
    }

    [Fact]
    public void The_transcript_keeps_only_what_the_user_and_the_agent_said_in_order()
    {
        ChatMessageView Say(long id, string role, string text) => new(id, role, Text: text);
        var markdown = CodeTranscript.ToMarkdown("ร้านค้า", "C:/work/shop",
        [
            Say(1, "user", "  ช่วยแก้ปุ่ม  "),
            Say(2, "tool", "ls"),
            Say(3, "assistant", "จัดให้ค่ะ"),
            Say(4, "assistant", "   "),
        ]);
        var expected = string.Join(Environment.NewLine, "# ร้านค้า", "`C:/work/shop`", "", $"**{Loc.T("workspace.transcript_user")}**", "", "ช่วยแก้ปุ่ม", "", $"**{Loc.T("workspace.transcript_agent")}**", "", "จัดให้ค่ะ", "");
        Assert.Equal(expected, markdown);
        Assert.StartsWith("# " + Loc.T("workspace.session_untitled"), CodeTranscript.ToMarkdown("", "", []));
    }

    [Fact]
    public void The_transcript_and_style_choices_are_kept_and_bad_values_fall_back()
    {
        var state = new WorkspaceLayoutState { TranscriptOnly = true, OutputStyle = ChatStyles.Learning };
        var back = WorkspaceLayoutState.FromJson(state.ToJson());
        Assert.Equal((true, "learning"), (back.TranscriptOnly, back.OutputStyle));
        Assert.Equal((true, "learning"), (state.Clone().TranscriptOnly, state.Clone().OutputStyle));
        var bad = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"transcriptOnly":"yes","outputStyle":"loud"}"""));
        Assert.Equal((false, ""), (bad.TranscriptOnly, bad.OutputStyle));
        Assert.Equal((false, ""), (WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("{}")).TranscriptOnly, new WorkspaceLayoutState().OutputStyle));
    }

    [Fact]
    public void Sections_of_the_user_come_first_and_the_rest_stay_under_their_project()
    {
        var all = new[]
        {
            new CodeSessionView(1, "a", "/work/shop", LastMessageAt: "2026-12-06T10:00:00Z"),
            new CodeSessionView(2, "b", "/work/blog", LastMessageAt: "2026-12-06T09:00:00Z", Section: "zeta"),
            new CodeSessionView(3, "c", "/work/shop", LastMessageAt: "2026-12-06T08:00:00Z", Section: "alpha", Waiting: true),
            new CodeSessionView(4, "d", "/work/blog", LastMessageAt: "2026-12-06T07:00:00Z", Section: "alpha", Unread: true),
        };
        var rows = CodeSessionRows.Build(all);
        Assert.Equal(["# alpha", "3", "4", "# zeta", "2", "# shop", "1"], Lines(rows));
        Assert.Equal(["alpha", "zeta"], CodeSessionRows.Sections(all));
        Assert.Equal(["# zeta", "2"], Lines(CodeSessionRows.Build(all, new CodeSessionFilter(Text: "zeta"))));

        // A folded heading hides its sessions and says the most urgent thing about them.
        var folded = CodeSessionRows.Fold(rows, [CodeSessionRows.SectionKey("alpha"), rows[^2].Key]);
        Assert.Equal(["# alpha", "# zeta", "2", "# shop"], Lines(folded));
        Assert.True(folded[0].Collapsed);
        Assert.Equal(3, folded[0].Signal!.Id);
        Assert.Null(folded[^1].Signal);
        Assert.Equal(Lines(rows), Lines(CodeSessionRows.Fold(rows, [])));
    }

    [Fact]
    public void Folded_headings_are_remembered_with_the_layout()
    {
        var state = new WorkspaceLayoutState { CollapsedGroups = ["section:alpha", "folder:/work/shop"] };
        Assert.Equal(state.CollapsedGroups, WorkspaceLayoutState.FromJson(state.ToJson()).CollapsedGroups);
        Assert.Equal(state.CollapsedGroups, state.Clone().CollapsedGroups);
        Assert.Empty(WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"sessionCollapsed":7}""")).CollapsedGroups);
    }

    [Fact]
    public void A_folded_session_hides_what_is_under_it_and_says_what_needs_a_look()
    {
        CodeSessionView Make(long id, long? parent, bool unread = false) =>
            new(id, $"s{id}", "C:/p", ParentId: parent, Unread: unread, LastMessageAt: $"2026-12-0{9 - id}T00:00:00Z");
        var rows = CodeSessionRows.Build([Make(1, null), Make(2, 1), Make(3, 2, unread: true), Make(4, null)]);

        var open = CodeSessionRows.Fold(rows, []);
        Assert.Equal([1L, 2L, 3L, 4L], open.Where(row => !row.IsHeader).Select(row => row.Session!.Id));
        Assert.True(open.Single(row => row.Session?.Id == 1).HasChildren);
        Assert.False(open.Single(row => row.Session?.Id == 4).HasChildren);

        var folded = CodeSessionRows.Fold(rows, [CodeSessionRows.NodeKey(1)]);
        Assert.Equal([1L, 4L], folded.Where(row => !row.IsHeader).Select(row => row.Session!.Id));
        var parent = folded.Single(row => row.Session?.Id == 1);
        Assert.True(parent.Collapsed);
        Assert.Equal(3, parent.Signal!.Id);

        // A saved fold of a session that has nothing under it any more does nothing.
        Assert.False(CodeSessionRows.Fold(rows, [CodeSessionRows.NodeKey(4)]).Single(row => row.Session?.Id == 4).Collapsed);
    }

    [Fact]
    public void The_next_new_session_starts_with_the_last_one_s_choices_but_never_bypass()
    {
        var layout = new WorkspaceLayoutState();
        layout.Remember(new CodeSessionView(1, Mode: "plan", Model: "acme/fast", Effort: "medium"));
        Assert.Equal(("plan", "acme/fast", "medium"), (layout.ChatMode, layout.ChatModel, layout.ChatEffort));
        Assert.Equal("medium", WorkspaceLayoutState.FromJson(layout.ToJson()).ChatEffort);

        layout.Remember(new CodeSessionView(2, Mode: "bypass"));
        Assert.Equal(("build", "", ""), (layout.ChatMode, layout.ChatModel, layout.ChatEffort));
    }
}
