using System.Globalization;
using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>How a long answer is cut for reading aloud: soon, by whole words and characters, losing nothing.</summary>
public class SpeechChunksTests
{
    private static string Normalize(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void A_long_answer_starts_with_its_first_sentence_and_the_rest_is_about_six_hundred()
    {
        var sentence = "This is a sentence that says something useful for the listener. ";
        var text = string.Concat(Enumerable.Repeat(sentence, 60));
        var pieces = SpeechChunks.Split(text);
        Assert.True(pieces.Count > 3);
        Assert.InRange(pieces[0].Length, SpeechChunks.FirstMin, SpeechChunks.FirstMax);
        Assert.EndsWith(".", pieces[0]);
        Assert.All(pieces.Skip(1), piece => Assert.InRange(piece.Length, 1, SpeechChunks.PieceMax));
        // Nothing is lost and nothing is said twice.
        Assert.Equal(Normalize(text), string.Join(" ", pieces));
    }

    [Fact]
    public void A_short_sentence_is_not_read_alone_before_the_first_piece_is_long_enough()
    {
        var text = "Hi. " + string.Concat(Enumerable.Repeat("Then a much longer sentence follows here. ", 30));
        var pieces = SpeechChunks.Split(text);
        Assert.True(pieces[0].Length >= SpeechChunks.FirstMin);
    }

    [Fact]
    public void Thai_without_full_stops_is_cut_at_spaces_or_at_the_hard_limit()
    {
        var group = "ภาษาไทยไม่ใช้จุดเต็มประโยค";
        var text = string.Join(" ", Enumerable.Repeat(group, 120));
        var pieces = SpeechChunks.Split(text);
        Assert.All(pieces, piece => Assert.InRange(piece.Length, 1, SpeechChunks.HardMax));
        Assert.Equal(Normalize(text), string.Join(" ", pieces));
        // A run without any space is only cut when a piece would pass the hard limit.
        var run = new string('ก', 2500);
        var cut = SpeechChunks.Split(run);
        Assert.All(cut, piece => Assert.InRange(piece.Length, 1, SpeechChunks.HardMax));
        Assert.Equal(run, string.Concat(cut));
        Assert.Equal(3, cut.Count);
    }

    [Fact]
    public void A_cut_never_keeps_a_mark_from_its_consonant_or_a_leading_vowel_from_the_next()
    {
        var marked = string.Concat(Enumerable.Repeat("ก่ำ", 800));
        foreach (var piece in SpeechChunks.Split(marked))
        {
            Assert.DoesNotContain(CharUnicodeInfo.GetUnicodeCategory(piece[0]), (UnicodeCategory[])[UnicodeCategory.NonSpacingMark, UnicodeCategory.SpacingCombiningMark, UnicodeCategory.EnclosingMark]);
        }
        var leading = string.Concat(Enumerable.Repeat("เก", 800));
        foreach (var piece in SpeechChunks.Split(leading))
        {
            Assert.NotEqual('ก', piece[0]);
        }
    }

    [Fact]
    public void Code_blocks_and_link_addresses_are_not_read()
    {
        var text = "Here is how it works.\n```csharp\nvar secret = 42;\n```\nRead the guide at https://example.com/a/b for more, or [the manual](https://example.com/manual).\nThat is all.";
        var pieces = SpeechChunks.Split(text);
        Assert.DoesNotContain(pieces, piece => piece.Contains("secret"));
        Assert.DoesNotContain(pieces, piece => piece.Contains("https://"));
        Assert.Contains(pieces, piece => piece.Contains("Here is how it works"));
        Assert.Contains(pieces, piece => piece.Contains("the manual"));
        Assert.Contains(pieces, piece => piece.Contains("That is all"));
    }

    [Fact]
    public void Emoji_are_never_cut_in_half()
    {
        var text = string.Concat(Enumerable.Repeat("Smile 😀 and family 👨‍👩‍👧‍👦 and flag 🇹🇭 ", 200));
        var pieces = SpeechChunks.Split(text);
        foreach (var piece in pieces)
        {
            Assert.False(char.IsHighSurrogate(piece[^1]));
            Assert.False(char.IsLowSurrogate(piece[0]));
            Assert.False(piece[^1] is '\u200D' or '\uFE0F');
        }
        Assert.Equal(Normalize(text), string.Join(" ", pieces));
    }
}
