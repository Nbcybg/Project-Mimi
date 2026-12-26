using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>The shortcut list is data: it must stay complete, grouped, and true to the chat's setting.</summary>
public class ShortcutCatalogTests
{
    private static IEnumerable<(ShortcutSection Section, ShortcutRow Row)> Rows(bool ctrlEnterQueues = true) =>
        ShortcutCatalog.Sections(ctrlEnterQueues).SelectMany(section => section.Rows.Select(row => (section, row)));

    /// <summary>The single keys a row shows ("Enter / Tab · Esc" has three).</summary>
    private static IEnumerable<string> Keys(bool ctrlEnterQueues = true) =>
        Rows(ctrlEnterQueues).SelectMany(entry => entry.Row.Keys.Split([" / ", " · "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    [Fact]
    public void Every_row_has_keys_and_a_catalog_key()
    {
        Assert.All(Rows(), entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Row.Keys));
            // Any area (shortcuts.*, chat.*) as long as it is a written-out key.
            Assert.Matches(@"^[a-z][a-z0-9]*\.[a-z0-9_]+$", entry.Row.Text.Name);
        });
        Assert.All(ShortcutCatalog.Sections(true), section => Assert.Matches(@"^shortcuts\.group_[a-z0-9_]+$", section.Title.Name));
    }

    [Fact]
    public void The_groups_are_the_dialogs_order() =>
        Assert.Equal(
            ["shortcuts.group_everywhere", "shortcuts.group_chat", "shortcuts.group_writing", "shortcuts.group_files", "shortcuts.group_automation"],
            ShortcutCatalog.Sections(true).Select(section => section.Title.Name));

    [Theory]
    [InlineData("Ctrl+N")]
    [InlineData("Ctrl+K")]
    [InlineData("Ctrl+H")]
    [InlineData("Ctrl+I")]
    [InlineData("Ctrl+,")]
    [InlineData("Ctrl+Shift+W")]
    [InlineData("Ctrl+/")]
    [InlineData("F1")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+X")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+A")]
    [InlineData("Ctrl+Z")]
    [InlineData("Ctrl+Y")]
    [InlineData("Enter")]
    [InlineData("Shift+Enter")]
    [InlineData("Esc")]
    [InlineData("↑")]
    [InlineData("Ctrl+S")]
    [InlineData("Ctrl+O")]
    [InlineData("Ctrl+B")]
    [InlineData("Ctrl+Shift+B")]
    [InlineData("Ctrl+1…9")]
    [InlineData("Ctrl+Alt+Enter")]
    [InlineData("Ctrl+D")]
    [InlineData("Delete")]
    public void The_basics_are_listed(string key) => Assert.Contains(key, Keys());

    [Fact]
    public void The_send_note_follows_the_setting()
    {
        static string Note(bool ctrlEnterQueues) => ShortcutCatalog.Sections(ctrlEnterQueues)
            .SelectMany(section => section.Rows)
            .Single(row => row.Text.Name is "shortcuts.send_queue_note" or "shortcuts.send_interrupt_note").Text.Name;
        Assert.Equal("shortcuts.send_queue_note", Note(true));
        Assert.Equal("shortcuts.send_interrupt_note", Note(false));
    }

    [Fact]
    public void The_old_rows_are_still_there() =>
        Assert.All(
            ["shortcuts.send", "shortcuts.send_other", "shortcuts.help", "shortcuts.this_list", "shortcuts.flow_undo"],
            key => Assert.Contains(Rows(), entry => entry.Row.Text.Name == key));
}
