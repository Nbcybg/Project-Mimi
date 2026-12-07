using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>The inline Markdown of an agent's replies: bold, italic, code and links, and never losing a character.</summary>
public class MarkdownInlineTests
{
    private static string[] Shape(string text) => MarkdownInline.Parse(text)
        .Select(span => $"{(span.Bold ? "B" : "")}{(span.Italic ? "I" : "")}{(span.Code ? "C" : "")}:{span.Text}").ToArray();

    [Fact]
    public void Bold_italic_code_and_links_become_spans()
    {
        Assert.Equal([":run ", "C:npm test", ": and ", "B:fix", ": the ", "I:button"], Shape("run `npm test` and **fix** the *button*"));
        Assert.Equal([":see the docs now"], Shape("see [the docs](https://example.com/a?b=1) now"));
        Assert.Equal(["B:a ", "BI:b", "B: c"], Shape("**a *b* c**"));
    }

    [Fact]
    public void Plain_text_and_thai_stay_as_written()
    {
        Assert.Equal([":ช่วยแก้ปุ่ม checkout ให้หน่อย"], Shape("ช่วยแก้ปุ่ม checkout ให้หน่อย"));
        Assert.Empty(MarkdownInline.Parse(""));
        Assert.Equal([":snake_case and 2 * 3 = 6"], Shape("snake_case and 2 * 3 = 6"));
    }

    [Fact]
    public void Something_that_does_not_close_is_kept_as_it_was_typed()
    {
        // A reply that is still streaming ends half way through a mark.
        Assert.Equal([":half **bold"], Shape("half **bold"));
        Assert.Equal([":half `code"], Shape("half `code"));
        Assert.Equal([":a [link](http://x"], Shape("a [link](http://x"));
        Assert.Equal([":**"], Shape("**"));
        var text = "x **y** `z` *w* [l](u) tail";
        Assert.Equal("x y z w l tail", string.Concat(MarkdownInline.Parse(text).Select(span => span.Text)));
    }
}
