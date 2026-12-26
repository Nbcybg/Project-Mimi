using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>An answer still streaming: an open mark at the very end is drawn as it will look, not as raw characters.</summary>
public class MarkdownStreamingTests
{
    [Fact]
    public void An_open_fence_at_the_end_is_a_code_block_while_streaming()
    {
        var blocks = MessageFormat.Blocks("Here:\n```cs\nvar x = 1;", streaming: true);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("Here:", Assert.IsType<Block.Paragraph>(blocks[0]).Spans[0].Text);
        // The language label stays on the fence line, as on a finished block.
        Assert.Equal("var x = 1;", Assert.IsType<Block.Code>(blocks[1]).Text);
    }

    [Fact]
    public void The_same_text_when_finished_is_what_it_was()
    {
        const string text = "Here:\n```cs\nvar x = 1;";
        var paragraph = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks(text)));
        Assert.Contains(paragraph.Spans, span => span.Text.Contains("```cs"));
    }

    [Fact]
    public void A_closed_fence_then_a_second_open_one()
    {
        var blocks = MessageFormat.Blocks("```\na\n```\n```\nb", streaming: true);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("a", Assert.IsType<Block.Code>(blocks[0]).Text);
        Assert.Equal("b", Assert.IsType<Block.Code>(blocks[1]).Text);
    }

    [Fact]
    public void Triple_backticks_inside_inline_code_are_not_a_fence()
    {
        const string text = "The ` ``` ` marks a fence";
        Assert.DoesNotContain(MessageFormat.Blocks(text, streaming: true), block => block is Block.Code);
        // Also when the line ends right after the inline code.
        Assert.DoesNotContain(MessageFormat.Blocks("start: ` ``` `", streaming: true), block => block is Block.Code);
    }

    [Fact]
    public void A_whole_fence_on_one_line_does_not_hide_the_open_one_after_it()
    {
        var blocks = MessageFormat.Blocks("```a```\n```\nb", streaming: true);
        Assert.Equal(2, blocks.Count);
        Assert.Equal("a", Assert.IsType<Block.Code>(blocks[0]).Text);
        Assert.Equal("b", Assert.IsType<Block.Code>(blocks[1]).Text);
    }

    [Fact]
    public void An_open_fence_with_nothing_yet_is_an_empty_code_block()
    {
        var code = Assert.IsType<Block.Code>(Assert.Single(MessageFormat.Blocks("```", streaming: true)));
        Assert.Equal("", code.Text);
    }

    [Fact]
    public void A_half_bold_at_the_end_shows_bold_while_streaming()
    {
        var live = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("say **hel", streaming: true)));
        Assert.Contains(live.Spans, span => span is Span.Bold { Value: "hel" });
        var finished = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("say **hel")));
        Assert.Equal("say **hel", string.Concat(finished.Spans.Select(span => span.Text)));
    }

    [Fact]
    public void A_half_inline_code_at_the_end_is_code_while_streaming()
    {
        var live = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("run `dotnet", streaming: true)));
        Assert.Contains(live.Spans, span => span is Span.Code { Value: "dotnet" });
    }

    [Fact]
    public void A_comparison_is_not_a_half_highlight()
    {
        var live = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("if a == b", streaming: true)));
        Assert.DoesNotContain(live.Spans, span => span is Span.Highlight);
    }
}
