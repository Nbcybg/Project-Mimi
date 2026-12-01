using System.Text;
using System.Text.RegularExpressions;

namespace Mimi.Core.Tests;

/// <summary>
/// A string literal in C# source: where it is (from its first <c>$</c>/<c>@</c>/quote to past its last quote), its
/// words without the holes (escapes left as written), and the holes of an interpolated one (their code ranges).
/// </summary>
internal sealed record SourceString(int Start, int End, string Words, IReadOnlyList<(int Start, int End)> Holes);

/// <summary>
/// Enough of a C# lexer for the catalog guard: it finds every string literal (plain, verbatim, interpolated, raw),
/// also those inside interpolation holes, and is not fooled by comments or character literals.
/// </summary>
internal sealed partial class SourceText
{
    private readonly string source;
    private readonly List<SourceString> strings = [];
    private readonly StringBuilder code;

    private SourceText(string source)
    {
        this.source = source;
        code = new StringBuilder(source);
    }

    /// <summary>The literals in the order they start.</summary>
    public IReadOnlyList<SourceString> Strings => strings;

    /// <summary>The source with comments blanked (same length, so positions still fit).</summary>
    public string Code => code.ToString();

    public static SourceText Read(string source)
    {
        var text = new SourceText(source);
        text.Scan(0, inHole: false);
        text.strings.Sort((a, b) => a.Start.CompareTo(b.Start));
        return text;
    }

    private bool At(int index, string what) => string.CompareOrdinal(source, index, what, 0, what.Length) == 0;

    private void Blank(int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (code[i] != '\n') code[i] = ' ';
        }
    }

    /// <summary>Reads code from <paramref name="i"/>; in a hole it stops at the hole's closing brace.</summary>
    private int Scan(int i, bool inHole)
    {
        var depth = 0;
        while (i < source.Length)
        {
            if (At(i, "//"))
            {
                var end = source.IndexOf('\n', i);
                end = end < 0 ? source.Length : end;
                Blank(i, end);
                i = end;
                continue;
            }
            if (At(i, "/*"))
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal) + 2;
                Blank(i, end);
                i = end;
                continue;
            }
            if (source[i] == '\'')
            {
                var end = i + 1;
                while (source[end] != '\'') end += source[end] == '\\' ? 2 : 1;
                i = end + 1;
                continue;
            }
            var opening = Opening().Match(source, i);
            if (opening.Success)
            {
                i = String(i, opening);
                continue;
            }
            if (inHole)
            {
                if (source[i] is '(' or '[' or '{') depth++;
                else if (source[i] is ')' or ']' or '}')
                {
                    if (depth == 0 && source[i] == '}') return i;
                    depth--;
                }
            }
            i++;
        }
        return i;
    }

    private int String(int start, Match opening)
    {
        var dollars = opening.Groups[1].Value.Count(c => c == '$');
        var verbatim = opening.Groups[1].Value.Contains('@');
        var quote = opening.Index + opening.Length - 1;
        var quotes = 1;
        while (quote + quotes < source.Length && source[quote + quotes] == '"') quotes++;
        var words = new StringBuilder();
        var holes = new List<(int, int)>();
        int end;
        if (quotes >= 3 && !verbatim)
        {
            var close = new string('"', quotes);
            var braces = new string('{', Math.Max(1, dollars));
            var i = quote + quotes;
            while (!At(i, close))
            {
                if (dollars > 0 && At(i, braces))
                {
                    var hole = Scan(i + dollars, inHole: true);
                    holes.Add((i + dollars, hole));
                    i = hole + dollars;
                    continue;
                }
                words.Append(source[i++]);
            }
            end = i + quotes;
        }
        else
        {
            var i = quote + 1;
            while (true)
            {
                if (verbatim && At(i, "\"\"")) { words.Append('"'); i += 2; continue; }
                if (!verbatim && source[i] == '\\') { words.Append(source, i, 2); i += 2; continue; }
                if (source[i] == '"') break;
                if (dollars > 0 && source[i] == '{')
                {
                    if (At(i, "{{")) { words.Append('{'); i += 2; continue; }
                    var hole = Scan(i + 1, inHole: true);
                    holes.Add((i + 1, hole));
                    i = hole + 1;
                    continue;
                }
                if (dollars > 0 && At(i, "}}")) { words.Append('}'); i += 2; continue; }
                words.Append(source[i++]);
            }
            end = i + 1;
        }
        strings.Add(new SourceString(start, end, words.ToString(), holes));
        return end;
    }

    /// <summary>
    /// The top-level arguments of the call whose <c>(</c> is at <paramref name="open"/>, as source ranges.
    /// </summary>
    public IReadOnlyList<(int Start, int End)> Arguments(int open)
    {
        var skip = strings.ToDictionary(literal => literal.Start, literal => literal.End);
        var text = Code;
        var arguments = new List<(int, int)>();
        var depth = 0;
        var from = open + 1;
        for (var i = open + 1; i < text.Length; i++)
        {
            if (skip.TryGetValue(i, out var end)) { i = end - 1; continue; }
            if (text[i] == '\'')
            {
                i++;
                while (text[i] != '\'') i += text[i] == '\\' ? 2 : 1;
                continue;
            }
            if (text[i] is '(' or '[' or '{') depth++;
            else if (text[i] is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    arguments.Add((from, i));
                    return arguments;
                }
                depth--;
            }
            else if (text[i] == ',' && depth == 0)
            {
                arguments.Add((from, i));
                from = i + 1;
            }
        }
        throw new FormatException($"the call at {open} is not closed");
    }

    public int LineOf(int index) => source.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex(@"\G(\$+@?|@\$+|@)?""")]
    private static partial Regex Opening();
}
