using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The rail beside the chat: one station per thing said, in order.</summary>
public class ChatStationsTests
{
    [Fact]
    public void Stations_are_every_line_in_order_with_its_kind()
    {
        var lines = new CodeLine[]
        {
            new CodeLine.User("สวัสดี"),
            new CodeLine.Command("1", "run_shell", "ls -la"),
            new CodeLine.Reply("สวัสดีค่ะ"),
            new CodeLine.Notice("notice", false),
        };
        var stations = ChatStations.Of(lines);
        Assert.Equal([0, 1, 2, 3], stations.Select(station => station.Line));
        Assert.Equal(["user", "command", "reply", "notice"], stations.Select(station => station.Kind));
        Assert.Equal(["สวัสดี", "ls -la", "สวัสดีค่ะ", "notice"], stations.Select(station => station.Preview));
    }

    [Fact]
    public void A_long_preview_is_one_short_line()
    {
        var preview = ChatStations.PreviewOf("first line\nsecond line " + new string('x', 100));
        Assert.StartsWith("first line second line", preview);
        Assert.True(preview.Length <= ChatStations.PreviewLength + 1);
        Assert.EndsWith("…", preview);
    }

    [Fact]
    public void An_empty_conversation_has_no_stations() => Assert.Empty(ChatStations.Of([]));
}

/// <summary>The rail's thinning, its key and its "you are here".</summary>
public class ChatRailTests
{
    private static ChatStation Station(int line, string kind, string? preview = null) => new(line, kind, preview ?? $"{kind} {line}");

    [Fact]
    public void A_short_conversation_keeps_every_station()
    {
        var stations = Enumerable.Range(0, 10).Select(i => Station(i, "reply")).ToList();
        Assert.Equal(Enumerable.Range(0, 10), ChatStations.Choose(stations, 200));
    }

    [Fact]
    public void A_long_one_fits_the_height_with_at_least_fourteen_pixels_between_dots()
    {
        var stations = Enumerable.Range(0, 200).Select(i => Station(i, i % 3 == 0 ? "user" : "reply")).ToList();
        var height = 400;
        var chosen = ChatStations.Choose(stations, height);
        var capacity = (int)((height - 2 * ChatStations.RailMargin) / ChatStations.DotGap) + 1;
        Assert.True(chosen.Count <= capacity, $"{chosen.Count} dots do not fit {height}px");
        Assert.Equal([0, 199], new[] { chosen[0], chosen[^1] }); // first and last always stay
        Assert.Equal(chosen.Order(), chosen); // positions stay in order
        Assert.Equal(chosen.Count, chosen.Distinct().Count());
    }

    [Fact]
    public void Commands_go_first_then_notices_then_replies_then_users()
    {
        var stations = new List<ChatStation> { Station(0, "user") };
        for (var i = 0; i < 4; i++) stations.Add(Station(stations.Count, "command"));
        for (var i = 0; i < 3; i++) stations.Add(Station(stations.Count, "notice"));
        for (var i = 0; i < 4; i++) stations.Add(Station(stations.Count, "reply"));
        stations.Add(Station(stations.Count, "user"));
        // Room for six dots: the four commands and the three notices go before any reply does.
        var chosen = ChatStations.Choose(stations, ChatStations.RailMargin * 2 + ChatStations.DotGap * 5);
        var kept = chosen.Select(index => stations[index]).ToList();
        Assert.Equal(6, kept.Count);
        Assert.All(kept.Skip(1).SkipLast(1), station => Assert.Equal("reply", station.Kind));
        Assert.Equal("user", kept[0].Kind);
        Assert.Equal("user", kept[^1].Kind);
    }

    [Fact]
    public void Replies_are_thinned_evenly_and_never_all_dropped_for_users()
    {
        var stations = new List<ChatStation> { Station(0, "user") };
        for (var i = 0; i < 7; i++) stations.Add(Station(stations.Count, "reply"));
        stations.Add(Station(stations.Count, "user"));
        // Room for four: five replies go, spread over the whole run rather than cut from one end.
        var chosen = ChatStations.Choose(stations, ChatStations.RailMargin * 2 + ChatStations.DotGap * 3);
        var kept = chosen.Select(index => stations[index]).ToList();
        Assert.Equal(4, kept.Count);
        Assert.Equal([1, 7], kept.Where(station => station.Kind == "reply").Select(station => station.Line));
    }

    [Fact]
    public void Replies_are_thinned_evenly_over_the_whole_conversation()
    {
        var stations = Enumerable.Range(0, 60).Select(i => Station(i, "reply")).ToList();
        // Room for 40 dots.
        var chosen = ChatStations.Choose(stations, ChatStations.RailMargin * 2 + ChatStations.DotGap * 39);
        Assert.Equal(40, chosen.Count);
        // Neither half of the conversation is emptied before the other: with 60 replies and room for 40,
        // the old thinning kept 16 of the first half and 24 of the second.
        var firstHalf = chosen.Count(index => index < 30);
        var secondHalf = chosen.Count(index => index >= 30);
        Assert.True(Math.Abs(firstHalf - secondHalf) <= 1, $"{firstHalf} kept before the middle, {secondHalf} after");
        Assert.Equal([0, 59], new[] { chosen[0], chosen[^1] }); // first and last always stay
        Assert.Equal(chosen.Order(), chosen); // positions stay in order
        Assert.Equal(chosen.Count, chosen.Distinct().Count());
    }

    [Fact]
    public void A_mixed_rail_thins_only_the_replies()
    {
        var stations = new List<ChatStation> { Station(0, "user") };
        for (var i = 0; i < 60; i++) stations.Add(Station(stations.Count, "reply"));
        stations.Add(Station(stations.Count, "user"));
        var chosen = ChatStations.Choose(stations, ChatStations.RailMargin * 2 + ChatStations.DotGap * 39);
        Assert.Equal(40, chosen.Count);
        Assert.Equal("user", stations[chosen[0]].Kind);
        Assert.Equal("user", stations[chosen[^1]].Kind);
        var replies = chosen.Where(index => stations[index].Kind == "reply").ToList();
        Assert.Equal(38, replies.Count);
        Assert.True(Math.Abs(replies.Count(index => index < 31) - replies.Count(index => index >= 31)) <= 1);
    }

    [Fact]
    public void The_key_keeps_the_structure_and_not_the_words()
    {
        var branches = new[] { new ChatBranch(1, 7, "fork", 0) };
        var key = ChatStations.KeyOf([Station(0, "user"), Station(1, "reply")], branches);
        Assert.Equal(key, ChatStations.KeyOf([Station(0, "user", "สวัสดี"), Station(1, "reply", "an answer still growing")], branches));
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user")], branches)); // count
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(1, "command")], branches)); // kind
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(2, "reply")], branches)); // line
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(1, "reply")], [])); // branch
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(1, "reply")], [new ChatBranch(1, 7, "renamed", 0)])); // branch title
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(1, "reply")], [new ChatBranch(1, 7, "fork", 2)])); // below count
        Assert.NotEqual(key, ChatStations.KeyOf([Station(0, "user"), Station(1, "reply")], [new ChatBranch(2, 7, "fork", 0)])); // branch place
    }

    [Fact]
    public void A_fork_between_turns_leaves_from_the_last_station_of_the_turn_before_it()
    {
        ChatStation[] stations = [Station(0, "user"), Station(1, "reply"), Station(2, "command"), Station(3, "user"), Station(4, "reply")];
        Assert.Equal(2, ChatStations.LeaveIndex(stations, [0, 1, 2, 3, 4], users: 1));
    }

    [Fact]
    public void Commands_between_user_messages_belong_to_the_turn_before_the_fork()
    {
        ChatStation[] stations = [Station(0, "user"), Station(1, "command"), Station(2, "command"), Station(3, "user")];
        Assert.Equal(2, ChatStations.LeaveIndex(stations, [0, 1, 2, 3], users: 1));
    }

    [Fact]
    public void The_transcript_view_without_commands_leaves_from_the_reply()
    {
        ChatStation[] stations = [Station(0, "user"), Station(1, "reply"), Station(2, "user"), Station(3, "reply")];
        Assert.Equal(1, ChatStations.LeaveIndex(stations, [0, 1, 2, 3], users: 1));
    }

    [Fact]
    public void A_thinned_rail_leaves_from_the_nearest_drawn_station_at_or_before()
    {
        // Stations 0..9 thinned to 0, 4 and 9: the fork point (after the second user, at 7) is 6, so dot 4.
        ChatStation[] stations =
        [
            Station(0, "user"), Station(1, "reply"), Station(2, "reply"), Station(3, "reply"), Station(4, "reply"),
            Station(5, "reply"), Station(6, "reply"), Station(7, "user"), Station(8, "reply"), Station(9, "reply"),
        ];
        Assert.Equal(1, ChatStations.LeaveIndex(stations, [0, 4, 9], users: 1));
    }

    [Fact]
    public void A_fork_before_the_first_loaded_message_is_the_start_of_the_line()
    {
        ChatStation[] stations = [Station(0, "user"), Station(1, "reply")];
        Assert.Equal(-1, ChatStations.LeaveIndex(stations, [0, 1], users: 0));
        Assert.Equal(-1, ChatStations.LeaveIndex([], [], users: 1));
    }

    [Fact]
    public void A_fork_after_everything_is_the_last_station()
    {
        ChatStation[] stations = [Station(0, "user"), Station(1, "reply"), Station(2, "user"), Station(3, "reply")];
        Assert.Equal(3, ChatStations.LeaveIndex(stations, [0, 1, 2, 3], users: 2));
        Assert.Equal(3, ChatStations.LeaveIndex(stations, [0, 1, 2, 3], users: 9)); // more than loaded: still the end
    }

    [Fact]
    public void The_current_station_is_the_last_line_at_or_above_the_top()
    {
        double[] tops = [0, 100, 250, 400];
        Assert.Equal(0, ChatStations.CurrentIndex(tops, offset: 0, scrollableHeight: 1000));
        Assert.Equal(0, ChatStations.CurrentIndex(tops, offset: 50, scrollableHeight: 1000)); // 100 is below 50 + the margin
        Assert.Equal(1, ChatStations.CurrentIndex(tops, offset: 95, scrollableHeight: 1000)); // 100 is within the margin
        Assert.Equal(2, ChatStations.CurrentIndex(tops, offset: 240, scrollableHeight: 1000));
        Assert.Equal(3, ChatStations.CurrentIndex(tops, offset: 390, scrollableHeight: 1000)); // 400 is within the margin
    }

    [Fact]
    public void At_the_end_the_last_station_is_current_and_a_short_chat_stays_at_the_first()
    {
        double[] tops = [0, 100, 250, 400];
        Assert.Equal(3, ChatStations.CurrentIndex(tops, offset: 600, scrollableHeight: 600));
        Assert.Equal(3, ChatStations.CurrentIndex(tops, offset: 599, scrollableHeight: 600));
        Assert.Equal(0, ChatStations.CurrentIndex(tops, offset: 0, scrollableHeight: 0)); // nothing to scroll
        Assert.Equal(0, ChatStations.CurrentIndex([], offset: 50, scrollableHeight: 100)); // not measured yet
    }
}

/// <summary>The rail's branches: forks placed by the user messages written before they were made.</summary>
public class ChatBranchesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static ChatMessageView Message(int id, int seconds, string role = "user") =>
        new(id, role, CreatedAt: Start.AddSeconds(seconds).ToString("O"));

    private static CodeSessionView Session(int id, long? parent, int seconds, string title = "") =>
        new(id, Title: title, ParentId: parent, CreatedAt: Start.AddSeconds(seconds).ToString("O"));

    [Fact]
    public void A_fork_is_placed_by_the_user_messages_written_before_it()
    {
        var messages = new[] { Message(1, 0), Message(2, 10, "assistant"), Message(3, 20), Message(4, 30) };
        var sessions = new[] { Session(9, 1, 25), Session(10, 1, 40) }; // one between messages 3 and 4, one after all
        var branches = ChatBranches.Of(messages, sessions, 1);
        Assert.Equal(2, branches.Count);
        Assert.Equal(2, branches[0].At); // two user messages by 25 s (the answer at 10 s is no user message)
        Assert.Equal(3, branches[1].At); // made after the last user message: it leaves at the end
    }

    [Fact]
    public void A_pause_after_the_forks_moves_nothing()
    {
        var messages = new[] { Message(1, 0), Message(2, 10, "assistant"), Message(3, 20) };
        var later = messages.Append(Message(4, 3620)).ToArray(); // an hour of nothing, then one more message
        var sessions = new[] { Session(9, 1, 25) };
        Assert.Equal(2, ChatBranches.Of(messages, sessions, 1)[0].At);
        Assert.Equal(ChatBranches.Of(messages, sessions, 1)[0].At, ChatBranches.Of(later, sessions, 1)[0].At);
    }

    [Fact]
    public void A_message_at_the_fork_moment_counts_as_written_before()
    {
        var messages = new[] { Message(1, 10) };
        var branch = Assert.Single(ChatBranches.Of(messages, [Session(9, 1, 10)], 1));
        Assert.Equal(1, branch.At);
    }

    [Fact]
    public void A_fork_whose_time_cannot_be_read_goes_to_the_end()
    {
        var sessions = new[] { new CodeSessionView(9, ParentId: 1, CreatedAt: "not a time") };
        var branch = Assert.Single(ChatBranches.Of([Message(1, 0), Message(2, 10)], sessions, 1));
        Assert.Equal(2, branch.At);
    }

    [Fact]
    public void A_fork_before_any_message_is_at_the_start_and_its_tree_is_counted()
    {
        var messages = new[] { Message(1, 10), Message(2, 20) };
        var sessions = new[] { Session(9, 1, 0), Session(90, 9, 5), Session(91, 90, 6) }; // an early fork with two below it
        var branch = Assert.Single(ChatBranches.Of(messages, sessions, 1));
        Assert.Equal(0, branch.At);
        Assert.Equal(2, branch.Below);
        Assert.Equal(9, branch.SessionId);
    }

    [Fact]
    public void Sessions_of_another_parent_are_not_branches()
    {
        var sessions = new[] { Session(9, 2, 0), Session(10, 1, 1) };
        var branches = ChatBranches.Of([], sessions, 1);
        Assert.Equal([10], branches.Select(branch => branch.SessionId));
        Assert.All(branches, branch => Assert.Equal(0, branch.At)); // no messages: it leaves at the start
    }
}
