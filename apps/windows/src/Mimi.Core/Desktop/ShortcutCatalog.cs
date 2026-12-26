namespace Mimi.Core.Desktop;

/// <summary>One line of the shortcut list: the keys as a person sees them, and what they do.</summary>
public sealed record ShortcutRow(string Keys, TextKey Text);

/// <summary>A group of the shortcut list (Everywhere, Chat, …) with its heading.</summary>
public sealed record ShortcutSection(TextKey Title, IReadOnlyList<ShortcutRow> Rows);

/// <summary>
/// Every key the Windows app answers to, as data: the window (MainWindow.Shortcuts), the chat's message
/// box, the Workspace and the automation editor each handle some, and the list (Ctrl+/) is built from
/// this so nothing a person can use is left out - and a test can check it stays that way.
/// </summary>
public static class ShortcutCatalog
{
    private static ShortcutRow Row(string keys, TextKey text) => new(keys, text);

    private static ShortcutSection Group(TextKey title, params ShortcutRow[] rows) => new(title, rows);

    /// <param name="ctrlEnterQueues">
    /// The chat's Enter / Ctrl+Enter setting: when on Ctrl+Enter queues behind a running
    /// answer and Enter interrupts it; when off (the default) they are the other way round.
    /// </param>
    public static IReadOnlyList<ShortcutSection> Sections(bool ctrlEnterQueues) =>
    [
        Group(Loc.Key("shortcuts.group_everywhere"),
            Row("Ctrl+N", Loc.Key("shortcuts.new_chat")),
            Row("Ctrl+K", Loc.Key("shortcuts.search")),
            Row("Ctrl+H", Loc.Key("shortcuts.chats")),
            Row("Ctrl+I", Loc.Key("shortcuts.inbox")),
            Row("Ctrl+,", Loc.Key("shortcuts.settings")),
            Row("Ctrl+Shift+W", Loc.Key("shortcuts.workspace")),
            Row("Alt+←", Loc.Key("shortcuts.back")),
            Row("Ctrl+/", Loc.Key("shortcuts.this_list")),
            Row("F1", Loc.Key("shortcuts.help")),
            Row("Enter", Loc.Key("shortcuts.enter_go")),
            Row("Esc", Loc.Key("shortcuts.escape"))),
        Group(Loc.Key("shortcuts.group_chat"),
            Row("Enter / Shift+Enter", Loc.Key("shortcuts.send")),
            Row("Ctrl+Enter", Loc.Key("shortcuts.send_other")),
            Row("Enter / Ctrl+Enter", ctrlEnterQueues ? Loc.Key("shortcuts.send_queue_note") : Loc.Key("shortcuts.send_interrupt_note")),
            Row("Esc", Loc.Key("shortcuts.stop_or_take_back")),
            Row("↑", Loc.Key("shortcuts.edit_last")),
            Row("Win+.", Loc.Key("chat.emoji_or_press_win"))),
        Group(Loc.Key("shortcuts.group_writing"),
            Row("Ctrl+C", Loc.Key("shortcuts.copy")),
            Row("Ctrl+X", Loc.Key("shortcuts.cut")),
            Row("Ctrl+V", Loc.Key("shortcuts.paste")),
            Row("Ctrl+A", Loc.Key("shortcuts.select_all")),
            Row("Ctrl+Z", Loc.Key("shortcuts.undo")),
            Row("Ctrl+Y", Loc.Key("shortcuts.redo")),
            Row("↑ / ↓ · Enter / Tab · Esc", Loc.Key("shortcuts.slash_list"))),
        Group(Loc.Key("shortcuts.group_files"),
            Row("Ctrl+S / Ctrl+O", Loc.Key("shortcuts.files")),
            Row("Ctrl+B / Ctrl+Shift+B", Loc.Key("shortcuts.panels")),
            Row("Ctrl+1…9", Loc.Key("shortcuts.tabs")),
            Row("Enter", Loc.Key("shortcuts.browser_go")),
            Row("← / → · Home / Enter", Loc.Key("shortcuts.splitter")),
            Row("Ctrl+Alt+Enter", Loc.Key("shortcuts.fork_send"))),
        Group(Loc.Key("shortcuts.group_automation"),
            Row("Ctrl+Z", Loc.Key("shortcuts.flow_undo")),
            Row("Ctrl+Y / Ctrl+Shift+Z", Loc.Key("shortcuts.flow_redo")),
            Row("Ctrl+C / Ctrl+V", Loc.Key("shortcuts.flow_copy_paste")),
            Row("Ctrl+D", Loc.Key("shortcuts.flow_duplicate")),
            Row("Delete", Loc.Key("shortcuts.flow_delete")),
            Row("↑ / ↓ · Enter / Tab · Esc", Loc.Key("shortcuts.form_suggest"))),
    ];
}
