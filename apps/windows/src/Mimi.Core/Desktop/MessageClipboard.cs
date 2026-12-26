using System.Text;
using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>
/// The two copies a message offers: its words as plain text (what one reads) and the markdown as it was
/// written. The same rules that draw a message decide what its plain text is, so nothing shown is lost.
/// </summary>
public static class MessageClipboard
{
    /// <summary>The message as plain text: its words and code without the markup that shaped them.</summary>
    public static string PlainText(string text)
    {
        var words = new StringBuilder();
        var blocks = MessageFormat.Blocks(text ?? "");
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i > 0) words.Append('\n');
            switch (blocks[i])
            {
                case Block.Code code:
                    words.Append(code.Text);
                    break;
                case Block.Heading heading:
                    words.Append(SpanText(heading.Spans));
                    break;
                case Block.Paragraph paragraph:
                    words.Append(SpanText(paragraph.Spans));
                    break;
                case Block.Bullets bullets:
                    for (var item = 0; item < bullets.Items.Count; item++)
                    {
                        if (item > 0) words.Append('\n');
                        words.Append(bullets.Ordered ? $"{bullets.Start + item}. " : "• ").Append(SpanText(bullets.Items[item]));
                    }
                    break;
                case Block.Table table:
                    words.Append(string.Join(" | ", table.Header.Select(SpanText)));
                    foreach (var row in table.Rows) words.Append('\n').Append(string.Join(" | ", row.Select(SpanText)));
                    break;
            }
        }
        return words.ToString().TrimEnd();
    }

    /// <summary>Whether the text has markdown (a heading, list, table, code or styled words) that a plain copy loses.</summary>
    public static bool HasMarkdown(string text)
    {
        foreach (var block in MessageFormat.Blocks(text ?? ""))
        {
            if (block is not Block.Paragraph paragraph) return true;
            if (paragraph.Spans.Any(span => span is not Span.Plain)) return true;
        }
        return false;
    }

    private static string SpanText(IReadOnlyList<Span> spans) => string.Concat(spans.Select(span => span.Text));
}
