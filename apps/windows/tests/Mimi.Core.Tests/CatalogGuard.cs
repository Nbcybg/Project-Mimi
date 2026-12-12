using System.Net;
using System.Text.RegularExpressions;

namespace Mimi.Core.Tests;

/// <summary>A use of a catalog key; <c>Arguments</c> is null where the call cannot say what it fills in.</summary>
internal sealed record KeyUse(string Key, string Where, IReadOnlyList<string>? Arguments);

/// <summary>
/// Reads the app's sources for the two things the catalog tests need: which keys are used (and filled with what),
/// and which words reach the screen without going through the catalog.
/// </summary>
internal static partial class CatalogGuard
{
    /// <summary>
    /// The keys a C# file uses: the literals in the first argument of <c>Loc.T(…)</c> and in <c>Loc.Key(…)</c>.
    /// A key is never put together from pieces, so that this list is complete.
    /// </summary>
    public static (List<KeyUse> Uses, List<string> Problems) KeysInCode(string file, string source)
    {
        var text = SourceText.Read(source);
        var uses = new List<KeyUse>();
        var problems = new List<string>();
        var code = text.Code;
        foreach (Match call in LocCall().Matches(code))
        {
            // A "Loc.T(" written inside a string is not a call.
            if (text.Strings.Any(literal => literal.Start < call.Index && call.Index < literal.End && !literal.Holes.Any(hole => hole.Start <= call.Index && call.Index < hole.End))) continue;
            var where = $"{file}:{text.LineOf(call.Index)}";
            var arguments = text.Arguments(call.Index + call.Length - 1);
            var first = arguments[0];
            var literals = text.Strings.Where(literal => literal.Start >= first.Start && literal.End <= first.End).ToList();
            // In `status == "running" ? a : b` the compared word is not a key.
            var keys = literals.Where(literal => !Compared().IsMatch(code[first.Start..literal.Start])).ToList();
            if (literals.Count > 0 && keys.Count == 0) problems.Add($"{where}: no key in {code[first.Start..first.End].Trim()}");
            foreach (var key in keys.Where(key => key.Holes.Count > 0)) problems.Add($"{where}: a key must be written out, not interpolated");

            List<string>? names = [];
            if (call.Groups[1].Value == "T")
            {
                foreach (var (start, end) in arguments.Skip(1))
                {
                    var named = NamedArgument().Match(code[start..end].Trim());
                    if (named.Success) names.Add(named.Groups[1].Value);
                    else problems.Add($"{where}: write each value as (\"name\", value), not {code[start..end].Trim()}");
                }
            }
            else names = null;
            uses.AddRange(keys.Where(key => key.Holes.Count == 0).Select(key => new KeyUse(key.Words, where, names)));
        }
        return (uses, problems);
    }

    /// <summary>
    /// The lines where a static field or auto-property takes a text as its first value: it keeps whatever
    /// language was on when the type was first touched, for ever. (A lambda is run later, so what follows one is
    /// let be: <c>PerLanguage&lt;T&gt;</c> takes one.)
    /// </summary>
    public static IEnumerable<int> FrozenWords(string source)
    {
        var text = SourceText.Read(source);
        var code = new System.Text.StringBuilder(text.Code);
        foreach (var literal in text.Strings)
        {
            // The words of strings go: a ';' or a "=>" inside one is not code. Holes keep their code.
            for (var i = literal.Start; i < literal.End; i++)
            {
                if (!literal.Holes.Any(hole => hole.Start <= i && i < hole.End) && code[i] != '\n') code[i] = ' ';
            }
        }
        var plain = code.ToString();
        foreach (Match member in StaticValue().Matches(plain))
        {
            var depth = 0;
            var end = member.Index + member.Length;
            while (end < plain.Length && !(depth == 0 && plain[end] == ';'))
            {
                if (plain[end] is '(' or '[' or '{') depth++;
                else if (plain[end] is ')' or ']' or '}') depth--;
                end++;
            }
            var value = plain[(member.Index + member.Length)..end];
            var word = value.IndexOf("Loc.T(", StringComparison.Ordinal);
            if (word >= 0 && !value[..word].Contains("=>", StringComparison.Ordinal)) yield return text.LineOf(member.Index);
        }
    }

    // `static [readonly] Type Name =` or `static Type Name { get; } =`; not a method and not `=> …`.
    [GeneratedRegex(@"\bstatic\s+(?:readonly\s+)?[\w.<>\[\]?,() ]+?\s+\w+\s*(?:\{\s*get;(?:\s*(?:private\s+)?set;)?\s*\}\s*)?=(?![>=])")]
    private static partial Regex StaticValue();

    /// <summary>The keys a XAML file uses (<c>tr:Tr.Text="…"</c>); none of them takes values.</summary>
    public static IEnumerable<KeyUse> KeysInXaml(string file, string source) =>
        TrAttribute().Matches(XmlComment().Replace(source, "")).Select(match => new KeyUse(match.Groups[1].Value, file, []));

    /// <summary>A letter of a script other than Latin: Thai, Arabic, Chinese… Such text is always words for a person.</summary>
    private static bool ForeignLetter(char c) => c > 'ɏ' && char.IsLetter(c);

    /// <summary>
    /// The literals of a C# file that put words on screen without the catalog: any text in another script, and
    /// English written straight into a place that is shown.
    /// </summary>
    public static IEnumerable<(string Text, int Line, string Why)> HardcodedInCode(string source)
    {
        var text = SourceText.Read(source);
        var code = text.Code;
        foreach (var literal in text.Strings)
        {
            if (literal.Words.Any(ForeignLetter))
            {
                yield return (literal.Words, text.LineOf(literal.Start), "words in the code");
                continue;
            }
            var before = code[Math.Max(0, literal.Start - 160)..literal.Start];
            if ((ShownProperty().IsMatch(before) || ShownByCall().IsMatch(before)) && Word().IsMatch(Escape().Replace(literal.Words, " ")))
            {
                yield return (literal.Words, text.LineOf(literal.Start), "words written where they are shown");
            }
        }
    }

    /// <summary>The words a XAML file shows without the catalog: in an attribute that is shown, or as an element's text.</summary>
    public static IEnumerable<(string Text, string Why)> HardcodedInXaml(string source)
    {
        var body = XmlComment().Replace(source, "");
        foreach (Match attribute in XamlAttribute().Matches(body))
        {
            var name = attribute.Groups[1].Value;
            var value = WebUtility.HtmlDecode(attribute.Groups[2].Value);
            if (name.StartsWith("tr:Tr.", StringComparison.Ordinal)) continue;
            if (value.Any(ForeignLetter)) yield return (value, $"words in {name}");
            else if (ShownAttribute().IsMatch(name) && !value.StartsWith('{') && Word().IsMatch(value)) yield return (value, $"words in {name}");
        }
        foreach (Match node in TextNode().Matches(body))
        {
            var value = WebUtility.HtmlDecode(node.Groups[1].Value).Trim();
            // <Color x:Key="…">#FF171215</Color> and its like are values, not words.
            if (value.Length > 0 && !ColorValue().IsMatch(value) && (value.Any(ForeignLetter) || Word().IsMatch(value))) yield return (value, "words as element text");
        }
    }

    /// <summary>The lines of a web page of the app that hold text in another script outside comments.</summary>
    public static IEnumerable<(string Text, int Line)> HardcodedInPage(string source)
    {
        var body = PageComment().Replace(source, match => new string('\n', match.Value.Count(c => c == '\n')));
        var lines = body.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Any(ForeignLetter)) yield return (lines[i].Trim(), i + 1);
        }
    }

    [GeneratedRegex(@"\bLoc\.(T|Key)\(")]
    private static partial Regex LocCall();

    [GeneratedRegex(@"(==|!=|\bis|\bor)\s*$")]
    private static partial Regex Compared();

    [GeneratedRegex(@"^\(\s*""([A-Za-z_][A-Za-z0-9_]*)""\s*,")]
    private static partial Regex NamedArgument();

    [GeneratedRegex(@"tr:Tr\.\w+=""([^""]*)""")]
    private static partial Regex TrAttribute();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XmlComment();

    // `Text = "…"`, also behind a condition (`Text = on ? "…" : "…"`).
    [GeneratedRegex(@"(?<![\w])(Text|Content|Header|Title|PlaceholderText|PrimaryButtonText|SecondaryButtonText|CloseButtonText|OnContent|OffContent|Tip|Error|Info|Note)\s*=(?![=>])\s*(?:[^;{}=,()]*[?:]\s*)?$")]
    private static partial Regex ShownProperty();

    [GeneratedRegex(@"(?<![\w.])(?:Ui\.(?:Button|Section|Hint|Title|Field|Pill)|Win32\.(?:Ask|Tell)|toasts\.Show|new TrayItem|Item|Note|Status|SetStatus|Caption|ChoiceCard|Tell|Confirm|Complain|Small|(?:ToolTipService\.SetToolTip|AutomationProperties\.SetName)\([\w.]+,|ShowToast)\s*\(?\s*$")]
    private static partial Regex ShownByCall();

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$")]
    private static partial Regex ColorValue();

    [GeneratedRegex(@"[A-Za-z]{2}")]
    private static partial Regex Word();

    [GeneratedRegex(@"\\(u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{1,4}|.)")]
    private static partial Regex Escape();

    [GeneratedRegex(@"(?<![\w:.])((?:tr:)?[\w.]+)=""([^""]*)""")]
    private static partial Regex XamlAttribute();

    [GeneratedRegex(@"^(Text|Content|Header|Title|PlaceholderText|ToolTipService\.ToolTip|AutomationProperties\.Name|OnContent|OffContent|Description|Label|Message|PrimaryButtonText|SecondaryButtonText|CloseButtonText)$")]
    private static partial Regex ShownAttribute();

    [GeneratedRegex(@">([^<>]+)<")]
    private static partial Regex TextNode();

    [GeneratedRegex(@"<!--.*?-->|/\*.*?\*/|(?<![:\\])//[^\n]*", RegexOptions.Singleline)]
    private static partial Regex PageComment();
}
