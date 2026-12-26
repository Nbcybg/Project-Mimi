using System.Text.RegularExpressions;

namespace Mimi.Core.Protocol;

/// <summary>
/// How message text is shown, the same rules as the web client (app.js <c>renderText</c> / <c>inline</c>):
/// ``` blocks ```, `code`, **bold**, *actions*, ==highlight==, links and @mentions, plus # headings, - / 1. lists and
/// | pipe | tables | — never HTML.
/// </summary>
public abstract record Block
{
    /// <param name="Language">What the fence says it is ("python"), or empty.</param>
    public sealed record Code(string Text, string Language = "") : Block;
    public sealed record Paragraph(IReadOnlyList<Span> Spans) : Block;
    public sealed record Heading(int Level, IReadOnlyList<Span> Spans) : Block;
    /// <summary>A bullet list, or a numbered one that starts at <paramref name="Start"/>.</summary>
    public sealed record Bullets(bool Ordered, int Start, IReadOnlyList<IReadOnlyList<Span>> Items) : Block;
    /// <summary>Every row has as many cells as the header.</summary>
    public sealed record Table(IReadOnlyList<IReadOnlyList<Span>> Header, IReadOnlyList<IReadOnlyList<IReadOnlyList<Span>>> Rows) : Block;
}

public abstract record Span(string Text)
{
    public sealed record Plain(string Value) : Span(Value);
    public sealed record Code(string Value) : Span(Value);
    public sealed record Bold(string Value) : Span(Value);
    public sealed record Action(string Value) : Span(Value);
    /// <param name="Label">The words of a [name](address) link; without them the address is shown.</param>
    public sealed record Link(string Url, string? Label = null) : Span(Label ?? Url);
    public sealed record Mention(string Value) : Span(Value);
    public sealed record Highlight(string Value) : Span(Value);
}

public static partial class MessageFormat
{
    [GeneratedRegex(@"```(?:(?<language>[\w+#.-]*)[ \t]*\n)?([\s\S]*?)```")]
    private static partial Regex Fence();

    [GeneratedRegex(@"(`[^`\n]+`)|(\*\*[^*\n]+\*\*)|(\*[^*\n]+\*)|(https?://[^\s<>""')\]]+)|(@[\p{L}\p{M}\p{N}_-]+)|(==[^\s=](?:[^=\n]*[^\s=])?==)|(?<named>\[(?<label>[^\[\]\n]+)\]\((?<address>https?://(?:[^\s()]|\([^\s()]*\))+)\))")]
    private static partial Regex Inline();

    [GeneratedRegex(@"^\s{0,3}(#{1,6})\s+(.+?)(?:\s+#+)?\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*(?:[-*+•])\s+(\S.*)$")]
    private static partial Regex BulletItem();

    [GeneratedRegex(@"^\s*(\d{1,9})[.)]\s+(\S.*)$")]
    private static partial Regex NumberedItem();

    /// <summary>The line under a table's header: |---|:--:|---:| (at least one pipe, so a lone --- stays a rule of text).</summary>
    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex TableRule();

    /// <param name="streaming">The answer is still being written: a fence at the very end that has not closed yet is drawn as the code block it is becoming.</param>
    public static IReadOnlyList<Block> Blocks(string text, bool streaming = false)
    {
        // While an answer streams, the last fence may still be open: it is a code block already, not raw backticks.
        if (streaming && OpenFence(text) is { } open)
        {
            var growing = new List<Block>();
            if (!string.IsNullOrWhiteSpace(open.Head)) growing.AddRange(Blocks(open.Head));
            growing.Add(new Block.Code(open.Body));
            return growing;
        }
        var blocks = new List<Block>();
        var last = 0;
        foreach (Match match in Fence().Matches(text))
        {
            var before = text[last..match.Index];
            if (!string.IsNullOrWhiteSpace(before)) TextBlocks(before, blocks);
            blocks.Add(new Block.Code(match.Groups[1].Value.TrimEnd('\n'), match.Groups["language"].Value.ToLowerInvariant()));
            last = match.Index + match.Length;
        }
        var rest = text[last..];
        if (!string.IsNullOrWhiteSpace(rest)) TextBlocks(rest, blocks, streaming);
        if (blocks.Count == 0) blocks.Add(new Block.Paragraph(Spans("")));
        return blocks;
    }

    /// <summary>
    /// While an answer streams: the last fence line with no closing line after it, the text before it, and what
    /// was written inside it so far. A ``` inside a line (inline code, or a whole fence on one line) is not a fence.
    /// </summary>
    private static (string Head, string Body)? OpenFence(string text)
    {
        // Only what no closed fence already covers can still be open.
        var start = 0;
        foreach (Match match in Fence().Matches(text)) start = match.Index + match.Length;
        var open = -1;
        for (var lineStart = start; lineStart <= text.Length;)
        {
            var end = text.IndexOf('\n', lineStart);
            var line = end < 0 ? text[lineStart..] : text[lineStart..end];
            var trimmed = line.TrimStart();
            var atLineStart = lineStart == 0 || text[lineStart - 1] == '\n';
            if (atLineStart && trimmed.StartsWith("```", StringComparison.Ordinal) && !trimmed[3..].Contains("```", StringComparison.Ordinal))
                open = open < 0 ? lineStart : -1;
            if (end < 0) break;
            lineStart = end + 1;
        }
        if (open < 0) return null;
        var close = text.IndexOf('\n', open);
        var body = (close < 0 ? "" : text[(close + 1)..]).TrimEnd('\n');
        // The fence line's language label is dropped like a finished block's (Block.Code keeps only the words).
        return (text[..open], body);
    }

    /// <summary>
    /// How many blocks of <paramref name="before"/> are still exactly the first blocks of <paramref name="after"/>.
    /// While an answer streams only the last (open) block changes, so a screen keeps the finished ones and
    /// builds just the rest instead of every block again.
    /// </summary>
    public static int CommonPrefix(IReadOnlyList<Block> before, IReadOnlyList<Block> after)
    {
        var count = 0;
        while (count < before.Count && count < after.Count && Same(before[count], after[count])) count++;
        return count;
    }

    private static bool Same(Block a, Block b) => (a, b) switch
    {
        (Block.Code x, Block.Code y) => x.Text == y.Text,
        (Block.Paragraph x, Block.Paragraph y) => Same(x.Spans, y.Spans),
        (Block.Heading x, Block.Heading y) => x.Level == y.Level && Same(x.Spans, y.Spans),
        (Block.Bullets x, Block.Bullets y) => x.Ordered == y.Ordered && x.Start == y.Start && Same(x.Items, y.Items),
        (Block.Table x, Block.Table y) => Same(x.Header, y.Header)
            && x.Rows.Count == y.Rows.Count && x.Rows.Zip(y.Rows).All(pair => Same(pair.First, pair.Second)),
        _ => false,
    };

    // A span is a record: same type and same words.
    private static bool Same(IReadOnlyList<Span> a, IReadOnlyList<Span> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First == pair.Second);

    private static bool Same(IReadOnlyList<IReadOnlyList<Span>> a, IReadOnlyList<IReadOnlyList<Span>> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => Same(pair.First, pair.Second));

    /// <summary>
    /// The text between code fences: headings, lists and tables, and everything else as paragraphs (blank lines
    /// inside a paragraph stay, as they always did).
    /// </summary>
    private static void TextBlocks(string text, List<Block> blocks, bool streaming = false)
    {
        var lines = text.Replace("\r", "").Split('\n');
        var plain = new List<string>();
        bool Tail(int line) => streaming && line == lines.Length - 1;
        void Flush(bool live = false)
        {
            var joined = string.Join('\n', plain).Trim('\n');
            plain.Clear();
            if (!string.IsNullOrWhiteSpace(joined)) blocks.Add(new Block.Paragraph(Spans(joined, live)));
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (Heading().Match(line) is { Success: true } heading)
            {
                Flush();
                blocks.Add(new Block.Heading(heading.Groups[1].Length, Spans(heading.Groups[2].Value, Tail(i))));
                continue;
            }
            if (line.Contains('|') && i + 1 < lines.Length && lines[i + 1].Contains('|') && TableRule().IsMatch(lines[i + 1]))
            {
                var header = Cells(line);
                if (header.Count == Cells(lines[i + 1]).Count)
                {
                    Flush();
                    var rows = new List<IReadOnlyList<IReadOnlyList<Span>>>();
                    var next = i + 2;
                    while (next < lines.Length && lines[next].Contains('|') && !string.IsNullOrWhiteSpace(lines[next]))
                    {
                        var cells = Cells(lines[next]);
                        var row = new List<IReadOnlyList<Span>>();
                        for (var column = 0; column < header.Count; column++) row.Add(Spans(column < cells.Count ? cells[column] : "", Tail(next)));
                        rows.Add(row);
                        next++;
                    }
                    blocks.Add(new Block.Table(header.Select(cell => Spans(cell, Tail(i + 1))).ToList(), rows));
                    i = next - 1;
                    continue;
                }
            }
            var bullet = BulletItem().Match(line);
            var number = bullet.Success ? Match.Empty : NumberedItem().Match(line);
            if (bullet.Success || number.Success)
            {
                Flush();
                var ordered = number.Success;
                var start = ordered ? int.Parse(number.Groups[1].Value) : 1;
                var items = new List<IReadOnlyList<Span>>();
                var next = i;
                while (next < lines.Length)
                {
                    var item = ordered ? NumberedItem().Match(lines[next]) : BulletItem().Match(lines[next]);
                    if (!item.Success) break;
                    items.Add(Spans(item.Groups[ordered ? 2 : 1].Value, Tail(next)));
                    next++;
                }
                blocks.Add(new Block.Bullets(ordered, start, items));
                i = next - 1;
                continue;
            }
            plain.Add(line);
        }
        Flush(streaming);
    }

    /// <summary>The cells of one table row: the outer pipes are optional, and \| is a pipe inside a cell.</summary>
    private static List<string> Cells(string row)
    {
        var trimmed = row.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|")) trimmed = trimmed[..^1];
        return trimmed.Replace("\\|", "\u0001").Split('|').Select(cell => cell.Replace('\u0001', '|').Trim()).ToList();
    }

    /// <param name="streaming">The answer is still being written: a mark left open at the very end shows as the mark it will be, not as raw characters.</param>
    public static IReadOnlyList<Span> Spans(string text, bool streaming = false)
    {
        var spans = new List<Span>();
        var last = 0;
        foreach (Match match in Inline().Matches(text))
        {
            if (match.Index > last) spans.Add(new Span.Plain(text[last..match.Index]));
            var part = match.Value;
            spans.Add(
                match.Groups["named"].Success ? new Span.Link(match.Groups["address"].Value, match.Groups["label"].Value)
                : match.Groups[1].Success ? new Span.Code(part[1..^1])
                : match.Groups[2].Success ? new Span.Bold(part[2..^2])
                : match.Groups[3].Success ? new Span.Action(part[1..^1])
                : match.Groups[4].Success ? new Span.Link(part)
                : match.Groups[5].Success ? new Span.Mention(part)
                : new Span.Highlight(part[2..^2]));
            last = match.Index + match.Length;
        }
        var rest = text[last..];
        // While an answer streams, an opener at the very end without its closer yet is drawn as the mark it will be.
        if (streaming && OpenEnd(rest) is { } open)
        {
            if (open.At > 0) spans.Add(new Span.Plain(rest[..open.At]));
            spans.Add(open.Span);
        }
        else if (rest.Length > 0) spans.Add(new Span.Plain(rest));
        return spans;
    }

    /// <summary>The last opener of the rest (bold, highlight or inline code) that runs to its end with no closer.</summary>
    private static (int At, Span Span)? OpenEnd(string rest)
    {
        var at = -1;
        Span? span = null;
        void Take(int index, Span made)
        {
            if (index <= at) return;
            at = index;
            span = made;
        }

        var bold = rest.LastIndexOf("**", StringComparison.Ordinal);
        if (bold >= 0 && (bold == 0 || rest[bold - 1] != '*') && OpenBody(rest, bold + 2, '*') is { } boldWords)
            Take(bold, new Span.Bold(boldWords));
        var mark = rest.LastIndexOf("==", StringComparison.Ordinal);
        if (mark >= 0 && (mark == 0 || rest[mark - 1] != '=') && OpenBody(rest, mark + 2, '=') is { } markWords
            && !char.IsWhiteSpace(markWords[0]) && !char.IsWhiteSpace(markWords[^1]))
            Take(mark, new Span.Highlight(markWords));
        var tick = rest.LastIndexOf('`');
        if (tick >= 0 && (tick == 0 || rest[tick - 1] != '`') && OpenBody(rest, tick + 1, '`') is { } codeWords)
            Take(tick, new Span.Code(codeWords));
        // A single * is left alone: it is as often a bullet or times as an action still being written.
        return span is null ? null : (at, span);
    }

    /// <summary>The words after an opener, when they run to the end of the text with no newline and no marker of their own.</summary>
    private static string? OpenBody(string text, int start, char marker)
    {
        if (start >= text.Length) return null;
        for (var i = start; i < text.Length; i++)
            if (text[i] == marker || text[i] == '\n') return null;
        return text[start..];
    }

    /// <summary>
    /// A search snippet cut into plain and matched parts: every word of the query, case-insensitive,
    /// the earliest match first (app.js renderSearch).
    /// </summary>
    public static IReadOnlyList<(string Text, bool Match)> Highlight(string snippet, string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<(string, bool)>();
        var rest = snippet;
        while (rest.Length > 0)
        {
            var at = -1;
            var length = 0;
            foreach (var term in terms)
            {
                var found = rest.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (found >= 0 && (at < 0 || found < at))
                {
                    at = found;
                    length = term.Length;
                }
            }
            if (at < 0)
            {
                parts.Add((rest, false));
                break;
            }
            if (at > 0) parts.Add((rest[..at], false));
            parts.Add((rest.Substring(at, length), true));
            rest = rest[(at + length)..];
        }
        return parts;
    }

    /// <summary>
    /// The letter on an avatar without a picture: the first whole character of the name (an emoji is two chars),
    /// past a Thai vowel written before its consonant ("เลขา" is "ล").
    /// </summary>
    public static string Initial(string? name)
    {
        var characters = System.Globalization.StringInfo.GetTextElementEnumerator((name ?? "").Trim());
        while (characters.MoveNext())
        {
            var character = characters.GetTextElement();
            if (character.Length == 1 && "เแโใไ".Contains(character[0])) continue;
            // A Thai consonant without the vowel or tone mark that sits on it.
            if (character[0] is >= 'ก' and <= 'ฮ') return character[..1];
            return character.ToUpperInvariant();
        }
        return "?";
    }

    /// <summary>One line for a list or a notification: no code fences, no markup characters.</summary>
    public static string Preview(string text, int max = 160)
    {
        var flat = Regex.Replace(Speech.Parse(text).Text.Replace("```", " "), @"\s+", " ").Trim();
        flat = flat.Replace("**", "").Replace("==", "");
        return flat.Length > max ? flat[..max] + "…" : flat;
    }
}
