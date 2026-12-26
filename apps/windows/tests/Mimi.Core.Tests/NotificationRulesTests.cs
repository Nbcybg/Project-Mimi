using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>Which notifications become a Windows toast: the important ones the person did not just see.</summary>
public sealed class NotificationRulesTests
{
    [Theory]
    [InlineData("reminder")]
    [InlineData("task-result")]
    [InlineData("approval")]
    [InlineData("message")]
    public void Important_kinds_toast(string kind) =>
        Assert.True(NotificationRules.ShouldToast(kind, 4, null, false));

    [Fact]
    public void Info_notes_only_go_to_the_inbox() =>
        Assert.False(NotificationRules.ShouldToast("info", 4, null, true));

    [Fact]
    public void The_chat_on_screen_in_an_active_window_is_not_repeated()
    {
        Assert.False(NotificationRules.ShouldToast("task-result", 7, 7, true));
        // Another chat, or the same one in the tray (the window is not active): still a toast.
        Assert.True(NotificationRules.ShouldToast("task-result", 7, 8, true));
        Assert.True(NotificationRules.ShouldToast("task-result", 7, 7, false));
        // A notification with no chat opens nothing, so it is never "on screen".
        Assert.True(NotificationRules.ShouldToast("task-result", null, null, true));
    }

    [Fact]
    public void What_came_back_already_read_is_not_shown_again() =>
        Assert.False(NotificationRules.ShouldToast("reminder", 4, null, false, read: true));
}
