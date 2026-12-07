namespace Mimi.Core.Desktop;

/// <summary>A run of text inside a line and how it is written.</summary>
public sealed record InlineSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false);

/// <summary>
/// The small part of inline Markdown an agent's replies use: <c>**bold**</c>, <c>*italic*</c>, <c>`code`</c> and
/// <c>[text](url)</c> (shown as its text). Anything that does not close stays as it was written, so half a line that is still
/// streaming never loses characters.
/// </summary>
public static class MarkdownInline
{
    public static IReadOnlyList<InlineSpan> Parse(string text)
    {
        var spans = new List<InlineSpan>();
        var plain = new System.Text.StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            spans.Add(new InlineSpan(plain.ToString()));
            plain.Clear();
        }

        var at = 0;
        while (at < text.Length)
        {
            var c = text[at];
            if (c == '`' && Close(text, at + 1, "`") is var code and >= 0 && code > at + 1)
            {
                Flush();
                spans.Add(new InlineSpan(text[(at + 1)..code], Code: true));
                at = code + 1;
            }
            else if (c == '*' && at + 1 < text.Length && text[at + 1] == '*' && Close(text, at + 2, "**") is var bold and >= 0 && bold > at + 2)
            {
                Flush();
                // What is inside may be italic or code again, one level deep.
                foreach (var inner in Parse(text[(at + 2)..bold])) spans.Add(inner with { Bold = true });
                at = bold + 2;
            }
            else if (c == '*' && at + 1 < text.Length && text[at + 1] != ' ' && Close(text, at + 1, "*") is var italic and >= 0 && italic > at + 1 && text[italic - 1] != ' ')
            {
                Flush();
                foreach (var inner in Parse(text[(at + 1)..italic])) spans.Add(inner with { Italic = true });
                at = italic + 1;
            }
            else if (c == '[' && Link(text, at) is { } link)
            {
                plain.Append(link.Label);
                at = link.End;
            }
            else
            {
                plain.Append(c);
                at++;
            }
        }
        Flush();
        return spans;
    }

    private static int Close(string text, int from, string mark) => from >= text.Length ? -1 : text.IndexOf(mark, from, StringComparison.Ordinal);

    private static (string Label, int End)? Link(string text, int at)
    {
        var closeLabel = text.IndexOf(']', at + 1);
        if (closeLabel < 0 || closeLabel + 1 >= text.Length || text[closeLabel + 1] != '(') return null;
        var closeUrl = text.IndexOf(')', closeLabel + 2);
        return closeUrl < 0 ? null : (text[(at + 1)..closeLabel], closeUrl + 1);
    }
}
