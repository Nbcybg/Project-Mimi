using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>The two copies of a message: plain text for reading, markdown as it was written.</summary>
public class MessageClipboardTests
{
    [Fact]
    public void Plain_text_keeps_the_words_and_drops_the_markup()
    {
        Assert.Equal("bold and code", MessageClipboard.PlainText("**bold** and `code`"));
        Assert.Equal("Title", MessageClipboard.PlainText("# Title"));
        Assert.Equal("• one\n• two", MessageClipboard.PlainText("- one\n- two"));
        Assert.Equal("1. first\n2. second", MessageClipboard.PlainText("1. first\n2. second"));
        Assert.Equal("var x = 1;", MessageClipboard.PlainText("```csharp\nvar x = 1;\n```"));
        Assert.Equal("a | b\nc | d", MessageClipboard.PlainText("| a | b |\n|---|---|\n| c | d |"));
        Assert.Equal("see https://example.com", MessageClipboard.PlainText("see https://example.com"));
    }

    [Theory]
    [InlineData("plain words", false)]
    [InlineData("two\nlines", false)]
    [InlineData("**bold**", true)]
    [InlineData("`code`", true)]
    [InlineData("# heading", true)]
    [InlineData("- item", true)]
    [InlineData("```\ncode\n```", true)]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", true)]
    public void Markdown_is_known(string text, bool expected) => Assert.Equal(expected, MessageClipboard.HasMarkdown(text));
}
