using Mimi.Core.Chat;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>The "do it in the Workspace" offer: which answers hold a code block worth a file, and the request it carries.</summary>
public class WorkspaceOfferTests
{
    private static string Fence(string body, string language = "") => $"```{language}\n{body}\n```";

    private static string Lines(int count, string word = "line") =>
        string.Join("\n", Enumerable.Range(1, count).Select(i => $"{word} {i}"));

    private static string JsonLines(int count) =>
        "{\n" + string.Join("\n", Enumerable.Range(1, count - 2).Select(i => $"  \"key{i}\": {i},")) + "\n}";

    private static MessageItem Message(long id, bool user, string text) =>
        new($"m:{id}", id, user, user ? "คุณ" : "มิมิ", text, null, [], "", "10:00", null);

    [Fact]
    public void A_whole_html_page_is_worth_a_file()
    {
        Assert.True(WorkspaceOffer.Worth(Fence("<!doctype html>\n<html>\n<body>\n<h1>Game</h1>\n</body>\n</html>", "html")));
        // Case and leading spaces do not matter, and the fence need not name a language.
        Assert.True(WorkspaceOffer.Worth(Fence("  <HTML>\n<body>\n<p>hi</p>\n</body>\n</html>")));
    }

    [Fact]
    public void Four_lines_of_html_is_not()
    {
        Assert.False(WorkspaceOffer.Worth(Fence("<html>\n<body>\n<p>hi</p>\n</body>")));
        // A trailing newline is not a fifth line.
        Assert.False(WorkspaceOffer.Worth(Fence("<html>\n<body>\n<p>hi</p>\n</body>\n")));
    }

    [Fact]
    public void Json_needs_fifteen_lines()
    {
        Assert.True(WorkspaceOffer.Worth(Fence(JsonLines(15), "json")));
        Assert.False(WorkspaceOffer.Worth(Fence(JsonLines(14), "json")));
        // An unlabelled block that starts like JSON is read as JSON.
        Assert.True(WorkspaceOffer.Worth(Fence(JsonLines(15))));
        Assert.True(WorkspaceOffer.Worth(Fence("[\n" + Lines(13) + "\n]")));
        // A language that is not json is believed over the first character.
        Assert.False(WorkspaceOffer.Worth(Fence(JsonLines(15), "python")));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("txt")]
    [InlineData("log")]
    [InlineData("output")]
    [InlineData("console")]
    public void A_printout_of_thirty_lines_is_not_a_file(string language)
    {
        Assert.False(WorkspaceOffer.Worth(Fence(Lines(30), language)));
    }

    [Fact]
    public void Any_other_block_of_thirty_lines_is()
    {
        Assert.True(WorkspaceOffer.Worth(Fence(Lines(30), "python")));
        Assert.True(WorkspaceOffer.Worth(Fence(Lines(30))));
        Assert.False(WorkspaceOffer.Worth(Fence(Lines(29), "python")));
    }

    [Fact]
    public void A_short_snippet_is_not()
    {
        Assert.False(WorkspaceOffer.Worth(Fence("var x = 1;\nreturn x;", "ts")));
    }

    [Fact]
    public void Plain_prose_and_no_text_are_not()
    {
        Assert.False(WorkspaceOffer.Worth("ช่วยทำเกมให้หน่อย"));
        Assert.False(WorkspaceOffer.Worth(""));
        Assert.False(WorkspaceOffer.Worth(null));
    }

    [Fact]
    public void The_second_block_counts_even_when_the_first_does_not()
    {
        Assert.True(WorkspaceOffer.Worth(Fence("var x = 1;", "ts") + "\n\n" + Fence(Lines(30), "python")));
        Assert.False(WorkspaceOffer.Worth(Fence("var x = 1;", "ts") + "\n\n" + Fence(Lines(29), "python")));
    }

    [Fact]
    public void The_request_is_the_nearest_user_message_before_the_answer()
    {
        List<ChatItem> items =
        [
            Message(1, true, "first"),
            Message(2, false, "an older answer"),
            Message(3, true, "ทำเกมให้หน่อย"),
            Message(4, false, "a note from the agent"),
            Message(5, false, "the answer"),
        ];
        // Assistant messages in between are skipped, and a user message after the answer is not used.
        Assert.Equal("ทำเกมให้หน่อย", WorkspaceOffer.RequestFor(items, 5));
        Assert.Equal("first", WorkspaceOffer.RequestFor(items, 2));
    }

    [Fact]
    public void A_user_message_without_words_is_skipped()
    {
        List<ChatItem> items =
        [
            Message(1, true, "the real request"),
            Message(2, true, "  "),
            Message(3, false, "the answer"),
        ];
        Assert.Equal("the real request", WorkspaceOffer.RequestFor(items, 3));
    }

    [Fact]
    public void No_user_message_or_no_answer_gives_nothing()
    {
        List<ChatItem> items = [Message(1, false, "an answer with no question")];
        Assert.Equal("", WorkspaceOffer.RequestFor(items, 1));
        Assert.Equal("", WorkspaceOffer.RequestFor(items, 99));
        Assert.Equal("", WorkspaceOffer.RequestFor([], 1));
    }
}
