namespace Mimi.Core.Desktop;

/// <summary>One block of a plan's markdown as the plan tab draws it.</summary>
public abstract record MarkdownBlock
{
    public sealed record Heading(int Level, string Text) : MarkdownBlock;
    public sealed record Paragraph(string Text) : MarkdownBlock;
    /// <param name="Marker">"•" for a dash or star, or the number ("1.") of an ordered item.</param>
    public sealed record Item(string Marker, string Text, int Depth) : MarkdownBlock;
    public sealed record Code(string Text) : MarkdownBlock;
    public sealed record Rule : MarkdownBlock;
}

/// <summary>
/// The small part of markdown a plan uses: headings, lists, fenced code, rules and paragraphs. Anything else stays text.
/// Inline marks (bold, links) are left as written; a plan is read, not published.
/// </summary>
public static class MarkdownBlocks
{
    public static IReadOnlyList<MarkdownBlock> Parse(string markdown)
    {
        var blocks = new List<MarkdownBlock>();
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var code = new List<string>();
        var inCode = false;

        void Flush()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new MarkdownBlock.Paragraph(string.Join(" ", paragraph)));
            paragraph.Clear();
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    blocks.Add(new MarkdownBlock.Code(string.Join("\n", code)));
                    code.Clear();
                }
                else Flush();
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                code.Add(raw.TrimEnd('\r'));
                continue;
            }
            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }
            var hashes = trimmed.TakeWhile(c => c == '#').Count();
            if (hashes is >= 1 and <= 6 && trimmed.Length > hashes && trimmed[hashes] == ' ')
            {
                Flush();
                blocks.Add(new MarkdownBlock.Heading(hashes, trimmed[(hashes + 1)..].Trim()));
                continue;
            }
            if (trimmed is "---" or "***" or "___")
            {
                Flush();
                blocks.Add(new MarkdownBlock.Rule());
                continue;
            }
            var indent = line.Length - trimmed.Length;
            if (trimmed.Length > 2 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
            {
                Flush();
                blocks.Add(new MarkdownBlock.Item("•", trimmed[2..].Trim(), indent / 2));
                continue;
            }
            var digits = trimmed.TakeWhile(char.IsDigit).Count();
            if (digits is >= 1 and <= 3 && trimmed.Length > digits + 1 && trimmed[digits] == '.' && trimmed[digits + 1] == ' ')
            {
                Flush();
                blocks.Add(new MarkdownBlock.Item(trimmed[..(digits + 1)], trimmed[(digits + 2)..].Trim(), indent / 2));
                continue;
            }
            paragraph.Add(trimmed);
        }
        // A fence that was never closed still shows what was in it.
        if (inCode) blocks.Add(new MarkdownBlock.Code(string.Join("\n", code)));
        Flush();
        return blocks;
    }
}
