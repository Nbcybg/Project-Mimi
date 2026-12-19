using System.Globalization;
using System.Text.RegularExpressions;

namespace Mimi.Core.Chat;

/// <summary>
/// Cuts a long answer into the pieces read aloud: the first piece is the first sentence so sound starts
/// soon, the rest about 600 characters, cut at line ends before sentence ends before spaces. Thai has no
/// full stops, so a piece may grow to the next space (900 characters at most) rather than cut inside a
/// word group; a cut never splits a surrogate pair, a mark from its base, or a leading vowel from the
/// consonant after it. Code blocks and link addresses are left out.
/// </summary>
public static partial class SpeechChunks
{
    /// <summary>The first piece starts a sentence after at least this many characters.</summary>
    public const int FirstMin = 40;
    /// <summary>…and ends by this one (unless Thai leaves no space to cut at).</summary>
    public const int FirstMax = 200;
    /// <summary>What the later pieces aim for.</summary>
    public const int PieceMax = 600;
    /// <summary>The most one piece may hold when there is no space to cut at.</summary>
    public const int HardMax = 900;

    public static IReadOnlyList<string> Split(string text)
    {
        var clean = Clean(text);
        if (clean.Length == 0) return [];
        var pieces = new List<string>();
        var start = 0;
        while (start < clean.Length)
        {
            var end = End(clean, start, first: pieces.Count == 0);
            var piece = clean[start..end].Trim();
            if (piece.Length > 0) pieces.Add(piece);
            start = end;
            while (start < clean.Length && char.IsWhiteSpace(clean[start])) start++;
        }
        return pieces;
    }

    /// <summary>The text as it is read: code blocks and addresses gone, markup flattened, one blank line between paragraphs.</summary>
    private static string Clean(string text)
    {
        var noFences = Fence().Replace(text, "\n");
        var noLinks = MarkdownLink().Replace(noFences, "$1");
        var noUrls = Url().Replace(noLinks, " ");
        var lines = noUrls.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                if (kept.Count > 0 && kept[^1].Length > 0) kept.Add("");
                continue;
            }
            if (TableRule().IsMatch(line)) continue;
            line = Quote().Replace(line, "");
            line = Heading().Replace(line, "");
            line = Bullet().Replace(line, "");
            line = line.Replace("|", " ").Replace("**", "").Replace("__", "").Replace("==", "").Replace("~~", "");
            line = InlineCode().Replace(line, "$1");
            line = Emphasis().Replace(line, "$1");
            kept.Add(line.Trim());
        }
        var joined = string.Join('\n', kept);
        return Spaces().Replace(joined, match => match.Value.Contains('\n') ? "\n" : " ").Trim();
    }

    /// <summary>Where the piece from <paramref name="start"/> ends: a line end, else a sentence end, else a space, else the next space within <see cref="HardMax"/>.</summary>
    private static int End(string text, int start, bool first)
    {
        var limit = first ? FirstMax : PieceMax;
        if (text.Length - start <= limit) return text.Length;
        var min = start + (first ? FirstMin : 1);
        var max = start + limit;
        for (var at = max; at >= min; at--)
            if (text[at - 1] == '\n') return at;
        for (var at = max; at >= min; at--)
            if (IsSentenceEnd(text, at - 1)) return at;
        for (var at = max; at >= min; at--)
            if (char.IsWhiteSpace(text[at - 1])) return at;
        // Thai and the like: no space within the piece's size, so go on to the next one, up to the hard limit.
        var hard = Math.Min(text.Length, start + HardMax);
        for (var at = max + 1; at <= hard; at++)
            if (char.IsWhiteSpace(text[at - 1])) return at;
        var safe = Safe(text, hard);
        if (safe <= start)
        {
            safe = hard;
            if (safe < text.Length && char.IsHighSurrogate(text[safe - 1])) safe++;
        }
        return safe;
    }

    private static bool IsSentenceEnd(string text, int at)
    {
        if (text[at] is not ('.' or '!' or '?' or '…')) return false;
        if (at + 1 < text.Length && !char.IsWhiteSpace(text[at + 1]) && text[at + 1] is not ('"' or ')' or ']' or '”' or '’')) return false;
        // 3.14 and v1.2 are not sentence ends.
        if (text[at] == '.' && at > 0 && at + 1 < text.Length && char.IsDigit(text[at - 1]) && char.IsDigit(text[at + 1])) return false;
        return true;
    }

    /// <summary>The cut moved left until it splits nothing: no surrogate pair, no mark off its base, no leading vowel from its consonant.</summary>
    private static int Safe(string text, int at)
    {
        at = Math.Clamp(at, 0, text.Length);
        while (at > 0 && at < text.Length && Attached(text[at - 1], text[at])) at--;
        return at;
    }

    private static bool Attached(char before, char after)
    {
        if (char.IsHighSurrogate(before) && char.IsLowSurrogate(after)) return true;
        if (CharUnicodeInfo.GetUnicodeCategory(after) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) return true;
        if (after is '\u200D' or '\uFE0F' or '\u20E3') return true;
        if (before is '\u200D' or '\uFE0F' or '\u20E3') return true;
        // A Thai vowel written before its consonant (เแโใไ) belongs with it.
        if (before is >= 'เ' and <= 'ไ') return true;
        return false;
    }

    [GeneratedRegex(@"```[\s\S]*?(?:```|\z)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"\[([^\]\n]*)\]\([^)\s]*(?:\s+""[^""]*"")?\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://[^\s<>()\[\]""']+")]
    private static partial Regex Url();

    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)*\|?$")]
    private static partial Regex TableRule();

    [GeneratedRegex(@"^(?:>\s*)+")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^#{1,6}\s+")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[-*+•]\s+")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"`([^`\n]+)`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\*([^*\n]+)\*")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"[ \t]+|\n{3,}")]
    private static partial Regex Spaces();
}
