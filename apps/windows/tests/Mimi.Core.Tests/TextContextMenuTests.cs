using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class TextContextMenuTests
{
    [Theory]
    [InlineData("cut")]
    [InlineData("copy")]
    [InlineData("paste")]
    [InlineData("selectAll")]
    [InlineData("SELECTALL")]
    [InlineData("undo")]
    [InlineData("redo")]
    public void Editing_a_text_field_gets_a_menu(string name) => Assert.True(TextContextMenu.IsTextCommand(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("back")]
    [InlineData("reload")]
    [InlineData("inspect")]
    [InlineData("saveAs")]
    [InlineData("print")]
    [InlineData("copyImage")]
    [InlineData("copyLink")]
    [InlineData("spellCheck")]
    public void Browser_page_commands_are_not_text_commands(string? name) => Assert.False(TextContextMenu.IsTextCommand(name));

    [Theory]
    [InlineData("back")]
    [InlineData("forward")]
    [InlineData("reload")]
    [InlineData("copyLink")]
    [InlineData("openLinkInNewWindow")]
    public void The_embedded_browser_keeps_its_navigation_and_link_actions(string name) => Assert.True(TextContextMenu.IsBrowserCommand(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("saveAs")]
    [InlineData("print")]
    [InlineData("inspect")]
    [InlineData("copy")]
    public void The_embedded_browser_does_not_get_browser_only_commands_meant_for_text(string? name) => Assert.False(TextContextMenu.IsBrowserCommand(name));
}
