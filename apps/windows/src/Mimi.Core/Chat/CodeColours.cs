namespace Mimi.Core.Chat;

/// <summary>What a piece of code is: plain words, or one of the inks a language gives them.</summary>
public enum CodeInk { Plain, Comment, String, Number, Keyword }

/// <summary>A run of code starting at <paramref name="Start"/>, all drawn in one ink, never past a line's end.</summary>
public readonly record struct CodePiece(int Start, string Text, CodeInk Ink);

/// <summary>
/// Colours code for the chat's code blocks. It works a line at a time and remembers where the last complete
/// line began and what the language was inside at that point, so a block that streams in grows without being
/// coloured from the start again. Languages are known by name or alias (see <see cref="For"/>); an unknown
/// one stays plain.
/// </summary>
public sealed class CodeColourer
{
    // Each piece is one Run on screen: far past this, a text block of runs is slow to lay out.
    private const int MaxLength = 60_000;
    private const int MergeLength = 256;

    private static readonly Dictionary<string, Rules?> Catalogue = new(StringComparer.Ordinal);
    private static readonly object CatalogueGate = new();

    private readonly Rules rules;
    private string? text;
    private int committedStart;
    private LexState committedState = LexState.Normal;
    // In a page: the language a <script> or <style> tag being read will open, and the one the lexer is inside.
    private Rules? tag;
    private Rules? inside;
    private Rules? committedTag;
    private Rules? committedInside;

    private CodeColourer(Rules rules) => this.rules = rules;

    /// <summary>The colourer for a language's name or alias ("js", "tsx", "py", ...), or null when it is unknown.</summary>
    public static CodeColourer? For(string language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var key = language.Trim().ToLowerInvariant();
        Rules? rules;
        lock (CatalogueGate)
        {
            if (!Catalogue.TryGetValue(key, out rules)) Catalogue[key] = rules = Make(key);
        }
        return rules is null ? null : new CodeColourer(rules);
    }

    /// <summary>
    /// The pieces from <c>From</c> to the end of <paramref name="text"/>: a caller keeps the pieces it has before
    /// <c>From</c> and takes these for the rest. The unfinished last line is coloured each time; only complete
    /// lines are remembered. Text over <see cref="MaxLength"/> characters comes back plain.
    /// </summary>
    public (int From, IReadOnlyList<CodePiece> Pieces) Update(string text)
    {
        if (text.Length > MaxLength)
        {
            this.text = text;
            committedStart = 0;
            committedState = LexState.Normal;
            committedTag = committedInside = null;
            return (0, Plain(text));
        }
        var from = 0;
        var state = LexState.Normal;
        tag = inside = null;
        if (this.text is not null && text.StartsWith(this.text, StringComparison.Ordinal))
        {
            // Only what grew after the last complete line is coloured again.
            from = committedStart;
            state = committedState;
            tag = committedTag;
            inside = committedInside;
        }
        var pieces = Lex(text, from, state, out committedStart, out committedState);
        this.text = text;
        return (from, pieces);
    }

    private static List<CodePiece> Plain(string text)
    {
        var pieces = new List<CodePiece>();
        for (var pos = 0; pos < text.Length;)
        {
            var newline = text.IndexOf('\n', pos);
            var stop = newline < 0 ? text.Length : newline + 1;
            pieces.Add(new CodePiece(pos, text[pos..stop], CodeInk.Plain));
            pos = stop;
        }
        return pieces;
    }

    private List<CodePiece> Lex(string text, int from, LexState state, out int nextStart, out LexState nextState)
    {
        var pieces = new List<CodePiece>();
        var pos = from;
        var lineStart = from;
        var lineState = state;
        var lineTag = tag;
        var lineInside = inside;
        // With nothing complete yet, the next update colours from the same place again.
        nextStart = from;
        nextState = state;
        committedTag = tag;
        committedInside = inside;
        while (true)
        {
            var newline = text.IndexOf('\n', pos);
            var stop = newline < 0 ? text.Length : newline;
            var mark = pieces.Count;
            LexLine(text, pos, stop, ref state, pieces);
            if (newline < 0) break;
            Newline(pieces, mark, newline);
            // This line is complete: remember where it began and what was open there.
            nextStart = lineStart;
            nextState = lineState;
            committedTag = lineTag;
            committedInside = lineInside;
            pos = newline + 1;
            lineStart = pos;
            lineState = state;
            lineTag = tag;
            lineInside = inside;
            if (pos >= text.Length) break;
        }
        return pieces;
    }

    private void LexLine(string text, int start, int end, ref LexState state, List<CodePiece> pieces)
    {
        var i = start;
        while (i < end)
        {
            var active = inside ?? rules;
            var stop = end;
            if (inside is not null)
            {
                // The closing tag ends the script or style, whatever was open inside it.
                var close = text.IndexOf(inside.Css ? "</style" : "</script", i, end - i, StringComparison.OrdinalIgnoreCase);
                if (close == i)
                {
                    inside = null;
                    state = LexState.Normal;
                    continue;
                }
                if (close > i) stop = close;
            }
            switch (state.Mode)
            {
                case InkMode.Block:
                    i = Until(text, i, stop, state.Close, CodeInk.Comment, ref state, pieces);
                    break;
                case InkMode.MultiString:
                    i = StringBody(text, i, stop, ref state, pieces);
                    break;
                case InkMode.HtmlComment:
                    i = Until(text, i, stop, "-->", CodeInk.Comment, ref state, pieces);
                    break;
                case InkMode.HtmlTag:
                    i = HtmlTagBody(text, i, end, ref state, pieces);
                    break;
                default:
                    i = active.Html ? HtmlText(text, i, stop, ref state, pieces) : Normal(active, text, i, stop, ref state, pieces);
                    break;
            }
        }
    }

    private static int Normal(Rules rules, string text, int i, int end, ref LexState state, List<CodePiece> pieces)
    {
        var c = text[i];

        // Lua and PowerShell have openers that start like their line comments.
        if (rules.Lua && c == '-' && Starts(text, i, end, "--[["))
        {
            Add(pieces, i, "--[[", CodeInk.Comment);
            state = new LexState(InkMode.Block, "]]", '\0', false, false);
            return i + 4;
        }
        if (rules.Lua && c == '[' && Starts(text, i, end, "[["))
        {
            Add(pieces, i, "[[", CodeInk.String);
            state = new LexState(InkMode.MultiString, "]]", '\0', false, false);
            return i + 2;
        }
        if (rules.PowerShell && c == '<' && Starts(text, i, end, "<#"))
        {
            Add(pieces, i, "<#", CodeInk.Comment);
            state = new LexState(InkMode.Block, "#>", '\0', false, false);
            return i + 2;
        }
        foreach (var (open, close) in rules.BlockComments)
        {
            if (!Starts(text, i, end, open)) continue;
            Add(pieces, i, open, CodeInk.Comment);
            state = new LexState(InkMode.Block, close, '\0', false, false);
            return i + open.Length;
        }
        foreach (var lead in rules.LineComments)
        {
            if (!Starts(text, i, end, lead)) continue;
            if (lead == "#" && rules.HashBoundary && !HashStarts(text, i)) continue;
            Add(pieces, i, text[i..end], CodeInk.Comment);
            return end;
        }
        if (rules.VerbatimAt && c == '@' && i + 1 < end && text[i + 1] == '"')
        {
            Add(pieces, i, "@\"", CodeInk.String);
            state = new LexState(InkMode.MultiString, "\"", '"', false, true);
            return i + 2;
        }
        if (rules.TripleQuotes.IndexOf(c) >= 0 && Starts(text, i, end, new string(c, 3)))
        {
            Add(pieces, i, new string(c, 3), CodeInk.String);
            state = new LexState(InkMode.MultiString, new string(c, 3), c, rules.TripleBackslash, false);
            return i + 3;
        }
        if (rules.Backtick && c == '`')
        {
            Add(pieces, i, "`", CodeInk.String);
            state = new LexState(InkMode.MultiString, "`", '`', rules.BacktickEscapes, false);
            return i + 1;
        }
        if (rules.Rust && c == '\'')
        {
            // 'a' is a character; 'a and 'static are lifetimes, not the start of a string.
            var close = RustChar(text, i, end);
            if (close > i + 1)
            {
                Add(pieces, i, text[i..close], CodeInk.String);
                return close;
            }
            Add(pieces, i, "'", CodeInk.Plain);
            return i + 1;
        }
        if (rules.Quotes.IndexOf(c) >= 0)
        {
            // An apostrophe inside a word (YAML prose) is not the start of a string.
            if (rules.ProseApostrophes && c == '\'' && i > 0 && char.IsLetterOrDigit(text[i - 1]))
            {
                Add(pieces, i, "'", CodeInk.Plain);
                return i + 1;
            }
            var close = ScanOrdinary(text, i, end, c, escapes: !rules.PowerShell, doubled: rules.DoubledQuote);
            Add(pieces, i, text[i..close], CodeInk.String);
            return close;
        }
        if (rules.Css && c == '@' && i + 1 < end && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] == '-'))
        {
            var at = i + 2;
            while (at < end && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '-')) at++;
            Add(pieces, i, text[i..at], CodeInk.Keyword);
            return at;
        }
        if (char.IsAsciiDigit(c) && NumberStarts(text, i))
        {
            var stop = Number(text, i, end);
            Add(pieces, i, text[i..stop], CodeInk.Number);
            return stop;
        }
        if (char.IsAsciiLetter(c) || c == '_')
        {
            var stop = i + 1;
            while (stop < end && (char.IsAsciiLetterOrDigit(text[stop]) || text[stop] == '_')) stop++;
            var word = text[i..stop];
            Add(pieces, i, word, rules.Keywords.Contains(word) ? CodeInk.Keyword : CodeInk.Plain);
            return stop;
        }
        Add(pieces, i, text[i].ToString(), CodeInk.Plain);
        return i + 1;
    }

    private static int Until(string text, int i, int end, string close, CodeInk ink, ref LexState state, List<CodePiece> pieces)
    {
        var found = close.Length == 0 ? -1 : text.IndexOf(close, i, end - i, StringComparison.Ordinal);
        if (found < 0)
        {
            Add(pieces, i, text[i..end], ink);
            return end;
        }
        Add(pieces, i, text[i..(found + close.Length)], ink);
        state = LexState.Normal;
        return found + close.Length;
    }

    private static int StringBody(string text, int i, int end, ref LexState state, List<CodePiece> pieces)
    {
        var j = i;
        while (j < end)
        {
            var c = text[j];
            if (state.Backslash && c == '\\')
            {
                j = Math.Min(j + 2, end);
                continue;
            }
            if (state.Doubled && c == state.Quote && j + 1 < end && text[j + 1] == state.Quote)
            {
                j += 2;
                continue;
            }
            if (state.Close.Length > 0 && j + state.Close.Length <= end
                && string.CompareOrdinal(text, j, state.Close, 0, state.Close.Length) == 0)
            {
                j += state.Close.Length;
                Add(pieces, i, text[i..j], CodeInk.String);
                state = LexState.Normal;
                return j;
            }
            j++;
        }
        Add(pieces, i, text[i..end], CodeInk.String);
        return end;
    }

    private int HtmlTagBody(string text, int i, int end, ref LexState state, List<CodePiece> pieces)
    {
        var c = text[i];
        if (c is '"' or '\'')
        {
            var close = ScanOrdinary(text, i, end, c, escapes: false, doubled: false);
            Add(pieces, i, text[i..close], CodeInk.String);
            return close;
        }
        if (c == '>')
        {
            Add(pieces, i, ">", CodeInk.Plain);
            state = LexState.Normal;
            if (i == 0 || text[i - 1] != '/') inside = tag;
            tag = null;
            return i + 1;
        }
        var j = i + 1;
        while (j < end && text[j] is not ('"' or '\'' or '>')) j++;
        Add(pieces, i, text[i..j], CodeInk.Plain);
        return j;
    }

    private int HtmlText(string text, int i, int end, ref LexState state, List<CodePiece> pieces)
    {
        if (Starts(text, i, end, "<!--"))
        {
            Add(pieces, i, "<!--", CodeInk.Comment);
            state = new LexState(InkMode.HtmlComment, "-->", '\0', false, false);
            return i + 4;
        }
        if (text[i] == '<')
        {
            if (i + 1 < end && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] is '/' or '!' or '?'))
            {
                var j = i;
                Add(pieces, j, "<", CodeInk.Plain);
                j++;
                while (j < end && text[j] is '/' or '!' or '?')
                {
                    Add(pieces, j, text[j].ToString(), CodeInk.Plain);
                    j++;
                }
                var name = j;
                while (j < end && (char.IsAsciiLetterOrDigit(text[j]) || text[j] is '-' or '_' or ':')) j++;
                if (j > name) Add(pieces, name, text[name..j], CodeInk.Keyword);
                var closing = text[i + 1] == '/';
                var tagName = text.AsSpan(name, j - name);
                tag = closing ? null
                    : tagName.Equals("script", StringComparison.OrdinalIgnoreCase) ? PageScript
                    : tagName.Equals("style", StringComparison.OrdinalIgnoreCase) ? PageStyle
                    : null;
                state = new LexState(InkMode.HtmlTag, "", '\0', false, false);
                return j;
            }
            Add(pieces, i, "<", CodeInk.Plain);
            return i + 1;
        }
        // Prose between the tags: an apostrophe here is a word's, not a string's.
        var stop = text.IndexOf('<', i, end - i);
        if (stop < 0) stop = end;
        Add(pieces, i, text[i..stop], CodeInk.Plain);
        return stop;
    }

    private static int ScanOrdinary(string text, int i, int end, char quote, bool escapes, bool doubled)
    {
        var j = i + 1;
        while (j < end)
        {
            var c = text[j];
            if (escapes && c == '\\' && j + 1 < end)
            {
                j += 2;
                continue;
            }
            if (c == quote)
            {
                if (doubled && j + 1 < end && text[j + 1] == quote)
                {
                    j += 2;
                    continue;
                }
                return j + 1;
            }
            j++;
        }
        // An unterminated ordinary string ends at the end of its line.
        return end;
    }

    private static int RustChar(string text, int i, int end)
    {
        if (i + 2 < end && text[i + 1] != '\\' && text[i + 2] == '\'') return i + 3;
        if (i + 1 < end && text[i + 1] == '\\')
        {
            var close = text.IndexOf('\'', Math.Min(i + 3, end), end - Math.Min(i + 3, end));
            if (close >= 0) return close + 1;
        }
        return i;
    }

    private static bool NumberStarts(string text, int i)
    {
        if (i == 0) return true;
        var before = text[i - 1];
        return !char.IsAsciiLetterOrDigit(before) && before != '_' && before != '#' && before != '.';
    }

    private static int Number(string text, int i, int end)
    {
        var j = i;
        if (text[j] == '0' && j + 1 < end && "xXbBoO".IndexOf(text[j + 1]) >= 0)
        {
            j += 2;
            while (j < end && (char.IsAsciiLetterOrDigit(text[j]) || text[j] == '_')) j++;
            return j;
        }
        while (j < end && (char.IsAsciiDigit(text[j]) || text[j] == '_')) j++;
        if (j + 1 < end && text[j] == '.' && char.IsAsciiDigit(text[j + 1]))
        {
            j++;
            while (j < end && (char.IsAsciiDigit(text[j]) || text[j] == '_')) j++;
        }
        if (j < end && (text[j] == 'e' || text[j] == 'E'))
        {
            var k = j + 1;
            if (k < end && (text[k] == '+' || text[k] == '-')) k++;
            if (k < end && char.IsAsciiDigit(text[k]))
            {
                j = k;
                while (j < end && char.IsAsciiDigit(text[j])) j++;
            }
        }
        while (j < end && "fFuUlLdDmM".IndexOf(text[j]) >= 0) j++;
        return j;
    }

    private static bool HashStarts(string text, int i)
    {
        if (i == 0) return true;
        var before = text[i - 1];
        // $#, ${#x} and a colour like #fff are words, not comments.
        return char.IsWhiteSpace(before) || before is ';' or '|' or '&' or '(' or ')';
    }

    private static bool Starts(string text, int i, int end, string needle) =>
        i + needle.Length <= end && string.CompareOrdinal(text, i, needle, 0, needle.Length) == 0;

    private static void Newline(List<CodePiece> pieces, int mark, int at)
    {
        if (pieces.Count > mark)
        {
            var last = pieces[^1];
            pieces[^1] = last with { Text = last.Text + "\n" };
            return;
        }
        Add(pieces, at, "\n", CodeInk.Plain);
    }

    private static void Add(List<CodePiece> pieces, int start, string text, CodeInk ink)
    {
        if (text.Length == 0) return;
        if (pieces.Count > 0)
        {
            var last = pieces[^1];
            // A very long run is cut so joining stays cheap; never inside a Thai cluster or a surrogate pair.
            if (last.Ink == ink && !last.Text.EndsWith('\n') && (last.Text.Length < MergeLength || !char.IsAscii(text[0])))
            {
                pieces[^1] = last with { Text = last.Text + text };
                return;
            }
        }
        pieces.Add(new CodePiece(start, text, ink));
    }

    private enum InkMode { Normal, Block, MultiString, HtmlComment, HtmlTag }

    private readonly record struct LexState(InkMode Mode, string Close, char Quote, bool Backslash, bool Doubled)
    {
        public static readonly LexState Normal = new(InkMode.Normal, "", '\0', false, false);
    }

    private sealed class Rules
    {
        public string[] LineComments = [];
        public (string Open, string Close)[] BlockComments = [];
        public string Quotes = "";
        public string TripleQuotes = "";
        public bool TripleBackslash = true;
        public bool Backtick;
        public bool BacktickEscapes = true;
        public bool VerbatimAt;
        public bool Rust;
        public bool Html;
        public bool Lua;
        public bool PowerShell;
        public bool Css;
        public bool HashBoundary;
        public bool DoubledQuote;
        public bool ProseApostrophes;
        public HashSet<string> Keywords = new(StringComparer.Ordinal);
    }

    private static HashSet<string> Words(string words, bool ignoreCase = false)
    {
        var set = new HashSet<string>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries)) set.Add(word);
        return set;
    }

    private static Rules? Make(string key) => key switch
    {
        "javascript" or "js" or "jsx" or "mjs" or "cjs" or "typescript" or "ts" or "tsx" => Script(),
        "python" or "py" => Python(),
        "csharp" or "cs" or "c#" => CSharp(),
        "java" => Java(),
        "kotlin" or "kt" => Kotlin(),
        "go" or "golang" => Go(),
        "rust" or "rs" => Rust(),
        "c" or "h" or "cpp" or "c++" or "hpp" => CLike(),
        "php" => Php(),
        "ruby" or "rb" => Ruby(),
        "swift" => Swift(),
        "dart" => Dart(),
        "lua" => Lua(),
        "sql" => Sql(),
        "bash" or "sh" or "shell" or "zsh" => Bash(),
        "powershell" or "ps1" or "pwsh" => PowerShell(),
        "css" => Css(line: false),
        "scss" => Css(line: true),
        "json" => Json(comments: false, loose: false),
        "jsonc" => Json(comments: true, loose: false),
        "json5" => Json(comments: true, loose: true),
        "html" or "htm" or "xml" or "svg" or "vue" => Html(),
        "yaml" or "yml" => Yaml(),
        "toml" => Toml(),
        _ => null,
    };

    private static readonly Rules PageScript = Script();
    private static readonly Rules PageStyle = Css(line: false);

    private static Rules Script() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "'\"",
        Backtick = true,
        Keywords = Words("abstract any as async await bigint boolean break case catch class const continue debugger declare default delete do else enum export extends false finally for from function get if implements import in infer instanceof interface is keyof let namespace never new null number object of override private protected public readonly return satisfies set static string super switch symbol this throw true try type typeof undefined unknown var void while with yield"),
    };

    private static Rules Python() => new()
    {
        LineComments = ["#"],
        Quotes = "'\"",
        TripleQuotes = "'\"",
        TripleBackslash = true,
        Keywords = Words("and as assert async await break case class continue def del elif else except False finally for from global if import in is lambda match None nonlocal not or pass raise return True try while with yield"),
    };

    private static Rules CSharp() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"'",
        TripleQuotes = "\"",
        TripleBackslash = false,
        VerbatimAt = true,
        Keywords = Words("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false file finally fixed float for foreach global goto if implicit in init int interface internal is lock long nameof namespace new null object operator out override params partial private protected public readonly record ref required return sbyte sealed set short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield get"),
    };

    private static Rules Java() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"'",
        TripleQuotes = "\"",
        TripleBackslash = true,
        Keywords = Words("abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for goto if implements import instanceof int interface long native new null package permits private protected public record return sealed short static strictfp super switch synchronized this throw throws transient true try var void volatile while yield"),
    };

    private static Rules Kotlin() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"'",
        TripleQuotes = "\"",
        TripleBackslash = false,
        Keywords = Words("abstract actual annotation as break by catch class companion const constructor continue crossinline data delegate do dynamic else enum expect external false field file final finally for fun get if import in infix init inline inner interface internal is lateinit noinline null object open operator out override package param private property protected public receiver reified return sealed set setparam super suspend tailrec this throw true try typealias typeof val value var vararg when where while"),
    };

    private static Rules Go() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"'",
        Backtick = true,
        BacktickEscapes = false,
        Keywords = Words("break case chan const continue default defer else fallthrough false for func go goto if import interface iota map nil package range return select struct switch true type var"),
    };

    private static Rules Rust() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"",
        Rust = true,
        Keywords = Words("as async await bool break char const continue crate dyn else enum extern f32 f64 false fn for i128 i16 i32 i64 i8 if impl in isize let loop match mod move mut pub ref return self Self static str struct super trait true type u128 u16 u32 u64 u8 unsafe use usize where while yield"),
    };

    private static Rules CLike() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"'",
        Keywords = Words("alignas alignof auto bool break case catch char class const constexpr continue decltype default delete do double else enum explicit extern false float for friend goto if inline int long namespace new noexcept nullptr operator override private protected public register reinterpret_cast return short signed sizeof static static_cast struct switch template this throw true try typedef typename union unsigned using virtual void volatile while NULL std string vector"),
    };

    private static Rules Php() => new()
    {
        LineComments = ["//", "#"],
        BlockComments = [("/*", "*/")],
        Quotes = "'\"",
        Keywords = Words("abstract and array as break callable case catch class clone const continue declare default do echo else elseif empty enum eval exit extends false final finally fn for foreach function global goto if implements include include_once instanceof insteadof interface isset list match namespace new null or print private protected public readonly require require_once return static switch throw trait true try unset use var while xor yield"),
    };

    private static Rules Ruby() => new()
    {
        LineComments = ["#"],
        Quotes = "'\"",
        Keywords = Words("alias and attr_accessor attr_reader attr_writer begin break case class def defined? do else elsif end ensure false for if in include module next nil not or puts redo require rescue retry return self super then true undef unless until when while yield"),
    };

    private static Rules Swift() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "\"",
        TripleQuotes = "\"",
        TripleBackslash = false,
        Keywords = Words("actor any as associatedtype async await break case catch class continue default defer deinit do else enum extension fallthrough false fileprivate for func guard if import in init inout internal is let nil open operator precedencegroup private protocol public repeat rethrows return self Self some static struct subscript super switch throw throws true try typealias var where while"),
    };

    private static Rules Dart() => new()
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Quotes = "'\"",
        TripleQuotes = "'\"",
        TripleBackslash = true,
        Keywords = Words("abstract as assert async await base break case catch class const continue covariant default deferred do dynamic else enum export extends extension external factory false final finally for Function get hide if implements import in interface is late library mixin new null on operator part required rethrow return sealed set show static super switch sync this throw true try type typedef var void when while with yield"),
    };

    private static Rules Lua() => new()
    {
        LineComments = ["--"],
        Quotes = "'\"",
        Lua = true,
        Keywords = Words("and break do else elseif end false for function goto if in local nil not or repeat return then true until while"),
    };

    private static Rules Sql() => new()
    {
        LineComments = ["--"],
        BlockComments = [("/*", "*/")],
        Quotes = "'\"",
        DoubledQuote = true,
        Keywords = Words("as and asc avg begin between boolean by case check commit count create date declare default delete desc distinct drop else end exists false foreign from full function group having if in index inner insert int integer into is join key left like limit max min not null offset on or order outer primary procedure references returning right rollback select set sum table text then timestamp trigger true union unique update values varchar view when where while with", ignoreCase: true),
    };

    private static Rules Bash() => new()
    {
        LineComments = ["#"],
        HashBoundary = true,
        Quotes = "'\"",
        Keywords = Words("alias case coproc declare do done echo elif else esac exit export false fi for function if in local readonly return select set shift source test then time true unset until while"),
    };

    private static Rules PowerShell() => new()
    {
        LineComments = ["#"],
        Quotes = "'\"",
        PowerShell = true,
        Keywords = Words("begin break catch class continue data define do dynamicparam else elseif end enum exit filter finally for foreach from function hidden if in param process return static switch throw trap try until using var while workflow true false null", ignoreCase: true),
    };

    private static Rules Css(bool line)
    {
        var rules = new Rules
        {
            BlockComments = [("/*", "*/")],
            Quotes = "'\"",
            Css = true,
        };
        if (line) rules.LineComments = ["//"];
        return rules;
    }

    private static Rules Json(bool comments, bool loose)
    {
        var rules = new Rules
        {
            Quotes = loose ? "'\"" : "\"",
            Keywords = Words(loose ? "true false null Infinity NaN" : "true false null"),
        };
        if (comments)
        {
            rules.LineComments = ["//"];
            rules.BlockComments = [("/*", "*/")];
        }
        return rules;
    }

    private static Rules Html() => new() { Html = true };

    private static Rules Yaml() => new()
    {
        LineComments = ["#"],
        HashBoundary = true,
        Quotes = "'\"",
        ProseApostrophes = true,
        Keywords = Words("true false null yes no on off"),
    };

    private static Rules Toml() => new()
    {
        LineComments = ["#"],
        Quotes = "'\"",
        TripleQuotes = "'\"",
        TripleBackslash = true,
        Keywords = Words("true false"),
    };
}
