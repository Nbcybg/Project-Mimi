namespace Mimi.Core.Desktop;

public enum TextAction { Undo, Redo, Cut, Copy, Paste, SelectAll }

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

    /// <summary>
    /// The menu of a text box: always the same lines in the same places, greyed out when they cannot work now.
    /// Paste stays on: a picture or files on the clipboard are not "text to paste", but the message box takes them.
    /// A password offers neither Copy nor Cut, and a read-only box nothing that changes it.
    /// </summary>
    public static IReadOnlyList<(TextAction Action, bool Enabled)> ForInput(bool secret, bool readOnly, bool hasSelection, bool hasText, bool canUndo, bool canRedo)
    {
        var items = new List<(TextAction, bool)>();
        if (!secret && !readOnly)
        {
            items.Add((TextAction.Undo, canUndo));
            items.Add((TextAction.Redo, canRedo));
        }
        if (!secret && !readOnly) items.Add((TextAction.Cut, hasSelection));
        if (!secret) items.Add((TextAction.Copy, hasSelection));
        if (!readOnly) items.Add((TextAction.Paste, true));
        items.Add((TextAction.SelectAll, hasText));
        return items;
    }

    public static bool IsTextCommand(string? name) => name is not null && TextCommands.Contains(name);

    public static bool IsBrowserCommand(string? name) => name is not null && BrowserCommands.Contains(name);
}
