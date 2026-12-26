using System.Diagnostics;
using Mimi.Core.Chat;
using Xunit.Abstractions;

namespace Mimi.Core.Tests;

/// <summary>Colouring code blocks: the inks, the exact words kept, and streaming without a restart.</summary>
public class CodeColoursTests
{
    private readonly ITestOutputHelper output;

    public CodeColoursTests(ITestOutputHelper output) => this.output = output;

    /// <summary>A snippet of each family: it must keep its exact text and colour something.</summary>
    public static TheoryData<string, string> Families => new()
    {
        { "csharp", "public int Add(int a, int b) // sum\n{\n    var s = \"a\\\"b\";\n    return a + b; /* done */\n}\n" },
        { "python", "def f(x):\n    '''one\ntwo'''\n    return x  # done\n" },
        { "json", "{\"a\": [1, 2.5e3, true, null], \"b\": \"x\\\"y\"}\n" },
        { "html", "<p class=\"x\">don't stop</p><!-- a\nb -->\n" },
        { "bash", "echo \"hi # there\" # note\nx=$#; y=${#x}\n" },
        { "sql", "SELECT id -- one\nFROM t /* two */ WHERE s = 'it''s';\n" },
        { "css", "a { color: #fff; /* note */ background: url('x.png'); }\n" },
        { "yaml", "key: \"a # b\" # note\nother: 12\n" },
        { "toml", "[table]\nname = '''one\ntwo''' # note\n" },
        { "lua", "local x = 1 -- note\n--[[ block\nstill ]] local y = 'a'\n" },
        { "powershell", "$x = \"a # b\" # note\n<# block\nstill #> Get-Item\n" },
    };

    private const string Growing =
        """
        const a = 1; // one
        const b = "two\"x";
        /* block
           still */
        const c = `t
        ${a}`;
        const d = 'it\'s';
        """;

    public static TheoryData<string, string> StreamingSamples => new()
    {
        { "javascript", Growing },
        { "python", "def f(x):\n    '''one\ntwo'''\n    return x  # done\n" },
        { "html", "<p class=\"x\">don't</p><!-- a\nb -->\n<div>ok</div>\n" },
        { "csharp", "var a = @\"one\n two\";\nvar n = 12; // end\n" },
    };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("brainfuck")]
    public void An_unknown_or_empty_language_stays_plain(string language) => Assert.Null(CodeColourer.For(language));

    [Theory]
    [InlineData("JS")]
    [InlineData("tsx")]
    [InlineData("C#")]
    [InlineData("py")]
    [InlineData("hpp")]
    [InlineData("zsh")]
    [InlineData("yml")]
    public void Names_and_aliases_are_known_whatever_their_case(string language) => Assert.NotNull(CodeColourer.For(language));

    [Theory]
    [MemberData(nameof(Families))]
    public void Every_family_colours_its_sample_and_keeps_every_character(string language, string sample)
    {
        var pieces = Lex(language, sample);
        Assert.Contains(pieces, piece => piece.Ink != CodeInk.Plain);
    }

    [Fact]
    public void Csharp_inks_comments_strings_numbers_and_keywords()
    {
        var pieces = Lex("csharp", "var n = 42; // note\nvar s = \"a\\\"b\";\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "var");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Number && piece.Text == "42");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("// note"));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "\"a\\\"b\"");
    }

    [Fact]
    public void Python_triple_quotes_run_across_lines()
    {
        var pieces = Lex("python", "x = '''one\ntwo''' # end\n");
        Assert.Equal("'''one\ntwo'''", string.Concat(pieces.Where(piece => piece.Ink == CodeInk.String).Select(piece => piece.Text)));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("# end"));
    }

    [Fact]
    public void A_javascript_template_literal_runs_across_lines()
    {
        var pieces = Lex("js", "let a = `one\ntwo ${x}`; // done\n");
        Assert.Equal("`one\ntwo ${x}`", string.Concat(pieces.Where(piece => piece.Ink == CodeInk.String).Select(piece => piece.Text)));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("// done"));
    }

    [Fact]
    public void A_csharp_verbatim_string_keeps_its_quotes_and_lines()
    {
        var pieces = Lex("csharp", "var s = @\"a\"\"b\";\nvar n = 1;\n");
        Assert.Equal("@\"a\"\"b\"", string.Concat(pieces.Where(piece => piece.Ink == CodeInk.String).Select(piece => piece.Text)));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Number && piece.Text == "1");
    }

    [Fact]
    public void Html_colours_comments_tags_and_attribute_values_and_leaves_prose_alone()
    {
        var pieces = Lex("html", "<p class=\"x\">don't stop</p><!-- a\nb -->\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "p");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "\"x\"");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Plain && piece.Text.Contains("don't stop"));
        Assert.DoesNotContain(pieces, piece => piece.Ink == CodeInk.String && piece.Text.Contains("don"));
        Assert.Equal("<!-- a\nb -->\n", string.Concat(pieces.Where(piece => piece.Ink == CodeInk.Comment).Select(piece => piece.Text)));
    }

    [Fact]
    public void In_shell_a_hash_is_a_comment_only_at_a_word_start()
    {
        var pieces = Lex("bash", "echo \"hi # there\" # note\nx=$#; y=${#x}\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "\"hi # there\"");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("# note"));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Plain && piece.Text.Contains("$#") && piece.Text.Contains("${#x}"));
        Assert.Single(pieces.Where(piece => piece.Ink == CodeInk.Comment)); // only the "# note"
    }

    [Fact]
    public void Sql_keywords_ignore_case_and_comments_have_two_forms()
    {
        var pieces = Lex("sql", "SELECT id -- one\nFROM t /* two */ WHERE s = 'it''s';\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "SELECT");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "FROM");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("-- one"));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text == "/* two */");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "'it''s'");
    }

    [Fact]
    public void In_css_a_hash_colour_is_not_a_comment()
    {
        var pieces = Lex("css", "a { color: #fff; /* note */ background: url('x.png'); }\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("/* note"));
        Assert.DoesNotContain(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.Contains("fff"));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "'x.png'");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Plain && piece.Text.Contains("#fff"));
    }

    [Fact]
    public void Json_inks_keys_values_numbers_and_literals()
    {
        var pieces = Lex("json", "{\"a\": [1, 2.5e3, true, null], \"b\": \"x\\\"y\"}\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "\"a\"");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Number && piece.Text == "1");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Number && piece.Text == "2.5e3");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "true");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "null");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text == "\"x\\\"y\"");
    }

    [Fact]
    public void A_rust_lifetime_is_not_a_string()
    {
        var pieces = Lex("rust", "fn f<'a>(x: &'a str) -> &'a str { x }\n");
        Assert.DoesNotContain(pieces, piece => piece.Ink == CodeInk.String);
        var chars = Lex("rust", "let c = 'x';\n");
        Assert.Contains(chars, piece => piece.Ink == CodeInk.String && piece.Text == "'x'");
    }

    [Fact]
    public void Words_and_digits_inside_an_identifier_are_not_coloured()
    {
        var pieces = Lex("c", "int ifx = abc123;\n");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "int");
        Assert.DoesNotContain(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "if");
        Assert.DoesNotContain(pieces, piece => piece.Ink == CodeInk.Number);
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Plain && piece.Text.Contains("abc123"));
    }

    [Theory]
    [MemberData(nameof(StreamingSamples))]
    public void Streaming_the_same_text_in_small_pieces_gives_the_same_inks(string language, string sample)
    {
        var once = Lex(language, sample);
        foreach (var step in new[] { 1, 7, 40 })
        {
            var streamed = Stream(language, sample, step);
            Assert.Equal(InkRuns(once), InkRuns(streamed));
        }
    }

    [Fact]
    public void A_later_update_reports_the_start_of_the_last_complete_line()
    {
        var colourer = CodeColourer.For("python")!;
        colourer.Update("a = 1\nb = 2\n");
        var (from, pieces) = colourer.Update("a = 1\nb = 2\nc = ");
        Assert.Equal(6, from); // "b = 2\n" begins there
        Assert.Equal("b = 2\nc = ", string.Concat(pieces.Select(piece => piece.Text)));
        var (next, _) = colourer.Update("a = 1\nb = 2\nc = \nd = ");
        Assert.Equal(6, next);
        var (later, _) = colourer.Update("a = 1\nb = 2\nc = \nd = 4");
        Assert.Equal(12, later); // "c = \n" became the last complete line
    }

    [Fact]
    public void Text_that_does_not_extend_the_old_text_starts_over()
    {
        var colourer = CodeColourer.For("python")!;
        colourer.Update("a = 1\nb = 2\n");
        var (from, pieces) = colourer.Update("zzz = 3\n");
        Assert.Equal(0, from);
        Assert.Equal("zzz = 3\n", string.Concat(pieces.Select(piece => piece.Text)));
    }

    [Fact]
    public void Very_large_text_is_plain()
    {
        var text = string.Concat(Enumerable.Repeat("x = \"s\"; // c\n", 20_000));
        Assert.True(text.Length > 60_000);
        var pieces = Lex("csharp", text);
        Assert.All(pieces, piece => Assert.Equal(CodeInk.Plain, piece.Ink));
    }

    [Fact]
    public void A_five_hundred_line_block_streams_within_a_generous_bound()
    {
        var sample = string.Concat(Enumerable.Range(1, 500).Select(line => $"var n{line} = {line} + \"s{line}\"; // line {line}\n"));
        var watch = Stopwatch.StartNew();
        var once = Lex("csharp", sample);
        var onceMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var streamed = Stream("csharp", sample, 40);
        watch.Stop();
        output.WriteLine($"one pass over {sample.Length} characters: {onceMs:F0} ms; streamed in 40-character pieces: {watch.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(InkRuns(once), InkRuns(streamed));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"streaming took {watch.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void Script_and_style_inside_a_page_are_coloured_as_their_own_languages()
    {
        const string page = "<!doctype html>\n<style>\nbody { color: #fff; /* bg */ }\n</style>\n<script>\nconst n = 1 < 2; // note </p>\nlet s = 'a';\n</script>\n<p>it's const 5</p>\n";
        var pieces = Lex("html", page);
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Comment && piece.Text.StartsWith("/* bg"));
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Keyword && piece.Text == "const");
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.String && piece.Text.StartsWith("'a'"));
        // After </script> it is prose again: no keyword, number or string there.
        var after = page.IndexOf("it's", StringComparison.Ordinal);
        Assert.Contains(pieces, piece => piece.Ink == CodeInk.Plain && piece.Text.Contains("it's const 5"));
        Assert.DoesNotContain(pieces, piece => piece.Start == after && piece.Ink != CodeInk.Plain);
        foreach (var step in new[] { 1, 7, 40 }) Assert.Equal(InkRuns(pieces), InkRuns(Stream("html", page, step)));
    }

    [Fact]
    public void A_backslash_does_not_escape_in_powershell_and_an_apostrophe_is_prose_in_yaml()
    {
        Assert.Contains(Lex("powershell", "Set-Location \"C:\\\" # go\n"), piece => piece.Ink == CodeInk.Comment);
        Assert.DoesNotContain(Lex("yaml", "name: Bob's cat\n"), piece => piece.Ink == CodeInk.String);
    }

    [Fact]
    public void A_long_line_is_cut_into_pieces_without_splitting_a_pair()
    {
        var line = string.Concat(Enumerable.Repeat("a, ", 400)) + string.Concat(Enumerable.Repeat("😀", 200));
        var pieces = Lex("js", line);
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, piece => Assert.False(char.IsLowSurrogate(piece.Text[0])));
    }

    // ---- helpers -----------------------------------------------------------------------------------

    /// <summary>Colours the whole text at once and checks the pieces cover it exactly.</summary>
    private static IReadOnlyList<CodePiece> Lex(string language, string text)
    {
        var colourer = CodeColourer.For(language);
        Assert.NotNull(colourer);
        var (from, pieces) = colourer!.Update(text);
        Assert.Equal(0, from);
        AssertSame(text, pieces);
        return pieces;
    }

    /// <summary>Feeds the text a step at a time, keeping the pieces before each update's From, as the app does.</summary>
    private static IReadOnlyList<CodePiece> Stream(string language, string text, int step)
    {
        var colourer = CodeColourer.For(language);
        Assert.NotNull(colourer);
        var pieces = new List<CodePiece>();
        for (var length = Math.Min(step, text.Length); length < text.Length; length = Math.Min(length + step, text.Length))
        {
            Feed(colourer!, text[..length], pieces);
        }
        Feed(colourer!, text, pieces);
        return pieces;
    }

    private static void Feed(CodeColourer colourer, string text, List<CodePiece> pieces)
    {
        var (from, next) = colourer.Update(text);
        pieces.RemoveAll(piece => piece.Start >= from);
        pieces.AddRange(next);
        AssertSame(text, pieces);
    }

    /// <summary>The pieces are contiguous, never empty, never run past a line end, and make the text again.</summary>
    private static void AssertSame(string text, IReadOnlyList<CodePiece> pieces)
    {
        var built = new System.Text.StringBuilder();
        var expected = 0;
        foreach (var piece in pieces)
        {
            Assert.Equal(expected, piece.Start);
            Assert.NotEmpty(piece.Text);
            var newline = piece.Text.IndexOf('\n');
            Assert.True(newline < 0 || newline == piece.Text.Length - 1, "a piece continues past a line end");
            built.Append(piece.Text);
            expected += piece.Text.Length;
        }
        Assert.Equal(text, built.ToString());
    }

    /// <summary>The inks and words, with neighbouring pieces of one ink merged: the segmentation may differ.</summary>
    private static string InkRuns(IReadOnlyList<CodePiece> pieces)
    {
        var runs = new List<(CodeInk Ink, string Text)>();
        foreach (var piece in pieces)
        {
            if (runs.Count > 0 && runs[^1].Ink == piece.Ink) runs[^1] = (piece.Ink, runs[^1].Text + piece.Text);
            else runs.Add((piece.Ink, piece.Text));
        }
        return string.Join("|", runs.Select(run => $"{run.Ink}:{run.Text}"));
    }
}
