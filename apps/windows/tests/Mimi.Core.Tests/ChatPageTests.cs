using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>The chat page's own rules: following the scroll, a folder's files, a text box's menu, day labels.</summary>
public class ChatPageTests
{
    [Fact]
    public void Scrolling_up_stops_following_and_the_same_place_again_does_not_resume_it()
    {
        var follow = new ScrollFollow();
        follow.Moved(1000, 1000);
        Assert.True(follow.Following);
        follow.Moved(950, 1000);
        follow.Moved(950, 1200); // an answer keeps growing below
        Assert.False(follow.Following);
        follow.Moved(1100, 1200);
        Assert.True(follow.Following);
    }

    [Fact]
    public void A_move_the_app_made_itself_does_not_stop_following_but_the_persons_step_up_does()
    {
        var follow = new ScrollFollow();
        follow.Moved(500, 4000);
        // The streaming answer is taller than the view: the app takes the view down to its end.
        follow.ScrollingTo(3800);
        follow.Moved(800, 4000); // on its way, in more than one step
        follow.Moved(3800, 4000); // arrived
        Assert.True(follow.Following);
        // The end moved further down and the app follows it again: still not the person.
        follow.ScrollingTo(4200);
        follow.Moved(4200, 4400);
        Assert.True(follow.Following);
        // The person's own step up stops it, whatever the app did before.
        follow.Moved(3600, 4400);
        Assert.False(follow.Following);
    }

    [Fact]
    public void A_list_that_got_shorter_keeps_following()
    {
        var follow = new ScrollFollow();
        follow.Moved(1000, 1000);
        follow.Moved(900, 940);
        Assert.True(follow.Following);
    }

    [Fact]
    public void Only_answers_that_came_while_away_are_counted()
    {
        var follow = new ScrollFollow();
        follow.Saw([1, 2]);
        follow.Leave();
        follow.Saw([1, 2, 3, 4]);
        Assert.Equal(2, follow.Unseen);
        follow.Follow();
        Assert.Equal(0, follow.Unseen);
    }

    [Fact]
    public void A_folder_gives_what_one_message_still_takes_and_no_dot_files()
    {
        var (take, more) = FolderFiles.Pick(["a.txt", ".env", @".git\config", @"sub\b.txt"], alreadyStaged: 0);
        Assert.Equal(["a.txt", @"sub\b.txt"], take);
        Assert.False(more);
        var (one, rest) = FolderFiles.Pick(["a.txt", "b.txt"], alreadyStaged: FolderFiles.PerMessage - 1);
        Assert.Equal(["a.txt"], one);
        Assert.True(rest);
    }

    [Fact]
    public void A_text_box_menu_keeps_its_lines_and_greys_what_cannot_work()
    {
        var empty = TextContextMenu.ForInput(secret: false, readOnly: false, hasSelection: false, hasText: false, canUndo: false, canRedo: false);
        Assert.Equal([TextAction.Undo, TextAction.Redo, TextAction.Cut, TextAction.Copy, TextAction.Paste, TextAction.SelectAll], empty.Select(item => item.Action));
        Assert.Equal([TextAction.Paste], empty.Where(item => item.Enabled).Select(item => item.Action));
        var password = TextContextMenu.ForInput(secret: true, readOnly: false, hasSelection: true, hasText: true, canUndo: true, canRedo: true);
        Assert.Equal([TextAction.Paste, TextAction.SelectAll], password.Select(item => item.Action));
        var readOnly = TextContextMenu.ForInput(secret: false, readOnly: true, hasSelection: true, hasText: true, canUndo: false, canRedo: false);
        Assert.Equal([TextAction.Copy, TextAction.SelectAll], readOnly.Select(item => item.Action));
    }

    [Fact]
    public void Today_and_yesterday_are_said_in_words()
    {
        var today = new DateOnly(2026, 3, 1);
        Assert.Equal(Loc.T("chat.day_today"), ChatViewModel.DayLabel(today, today));
        Assert.Equal(Loc.T("chat.day_yesterday"), ChatViewModel.DayLabel(today.AddDays(-1), today));
        // An older year says which year it was.
        Assert.NotEqual(ChatViewModel.DayLabel(new DateOnly(2026, 2, 1), today), ChatViewModel.DayLabel(new DateOnly(2025, 2, 1), today));
    }

    [Fact]
    public void A_removed_pending_message_leaves_the_others()
    {
        var timeline = new ChatTimeline(1)
            .AddPending(new PendingMessage("a", "one", [], Failed: "no"))
            .AddPending(new PendingMessage("b", "two", []));
        Assert.Equal("b", Assert.Single(timeline.ReplacePending("a", null).PendingList).ClientId);
    }
}
