namespace Mimi.Core.Desktop;

/// <summary>
/// The right-click menu of the native app only offers text editing (and, in the embedded browser,
/// the few browser actions the Electron window had). No "Save as", "Print", "Inspect" or other
/// page commands: the app is not a browser, only the Workspace pane uses one.
/// Names are WebView2's unlocalised context-menu item names, compared without case.
/// </summary>
public static class TextContextMenu
{
    private static readonly HashSet<string> TextCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "undo", "redo", "cut", "copy", "paste", "selectAll",
    };

    private static readonly HashSet<string> BrowserCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "back", "forward", "reload", "copyLink", "openLinkInNewWindow",
    };

    public static bool IsTextCommand(string? name) => name is not null && TextCommands.Contains(name);

    public static bool IsBrowserCommand(string? name) => name is not null && BrowserCommands.Contains(name);
}
