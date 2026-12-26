namespace Mimi.Core.Protocol;

/// <summary>
/// Which notifications raise a toast. One rule for the live socket and the catch-up after a
/// reconnect: "info" notes (a budget report, a connector message) stay in the inbox, and a chat
/// the person is looking at needs no toast.
/// </summary>
public static class NotificationRules
{
    /// <summary>True when this chat is the one on screen in an active window.</summary>
    public static bool SeenOnScreen(long? chatId, long? openChatId, bool windowActive) =>
        windowActive && openChatId is { } open && chatId == open;

    /// <summary>
    /// Whether a notification becomes a toast: not an "info" note, not one already read, and not
    /// for the chat on screen.
    /// </summary>
    public static bool ShouldToast(string kind, long? chatId, long? openChatId, bool windowActive, bool read = false) =>
        !read && kind != "info" && !SeenOnScreen(chatId, openChatId, windowActive);
}
