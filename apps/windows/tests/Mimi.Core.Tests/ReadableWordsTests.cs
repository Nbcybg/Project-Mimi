using Mimi.Core.Chat;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>What a person reads instead of a tool's name, an error's code or raw Markdown.</summary>
public class ReadableWordsTests
{
    public ReadableWordsTests() => Loc.Set("th");

    [Theory]
    [InlineData("E-AUTH-401", "failure.auth")]
    [InlineData("E-RATE-429", "failure.rate")]
    [InlineData("E-TIMEOUT", "failure.timeout")]
    [InlineData("E-SOMETHING", "failure.other")]
    [InlineData(null, "failure.other")]
    public void A_failure_says_what_to_do_first_and_keeps_the_code(string? code, string key)
    {
        var said = Failures.Said(code, "the model sent nothing for 120 s");
        Assert.StartsWith(Loc.T(Loc.Key(key)) + "\n", said);
        Assert.EndsWith($"{code ?? "E-INTERNAL"} · the model sent nothing for 120 s", said);
    }

    [Fact]
    public void A_stored_failure_is_told_apart_from_an_answer_that_talks_about_one()
    {
        Assert.Equal(Failures.Said("E-MODEL-404", "no such model\nsecond line"), Failures.Stored("ผิดพลาด [E-MODEL-404]: no such model\nsecond line"));
        Assert.Equal(Loc.T("chat.used_up_this_turns_budget"), Failures.Stored("ผิดพลาด [E-INTERNAL]: trace_budget"));
        Assert.Null(Failures.Stored("เจอ ผิดพลาด [E-MODEL-404]: no such model ใน log"));
        Assert.Contains(Loc.T("failure.folder"), Failures.Said("E-INTERNAL", "The folder C:/x is not inside the folders Mimi may work in"));
    }

    [Theory]
    [InlineData("write_file", "permission.write")]
    [InlineData("run_shell", "permission.shell")]
    [InlineData("pc_run_shell", "permission.shell")]
    [InlineData("gmail_send", "permission.mail")]
    [InlineData("send_file", "permission.send_file")]
    [InlineData("open_side_session", "permission.side")]
    [InlineData("delete_memory", "permission.memory")]
    [InlineData("delete_file", "permission.delete")]
    public void A_permission_question_is_a_sentence(string tool, string key) => Assert.Equal(Loc.T(Loc.Key(key)), PermissionWords.Asks(tool));

    [Fact]
    public void The_card_always_shows_the_command_and_folds_only_the_raw_input()
    {
        var request = new PermissionRequest("p", "run_shell", Risk: "exec", Summary: "rm -r build");
        var card = new PermissionItem("k", request, "Mimi", PermissionItem.DetailOf(request));
        Assert.Equal((Loc.T("permission.shell"), "rm -r build"), (card.Title, card.Detail));
        Assert.Contains("run_shell (exec)", card.Raw);
        // A tool nobody listed is named.
        Assert.Contains("odd_tool", PermissionWords.Asks("odd_tool"));
        // The coding questions are sentences already.
        var coding = new PermissionRequest("p", "code_send", Summary: "ส่งงานให้ session");
        var asked = new PermissionItem("k", coding, "Mimi", PermissionItem.DetailOf(coding));
        Assert.Equal(("ส่งงานให้ session", false, false), (asked.Title, asked.HasDetail, asked.HasRaw));
    }

    [Fact]
    public void A_named_link_shows_its_words_and_a_bare_one_its_address()
    {
        var spans = MessageFormat.Spans("ดู [ร้านกาแฟ](https://example.com/a_(b)) หรือ https://example.com/c และ [x] (y)");
        Assert.Equal([("ร้านกาแฟ", "https://example.com/a_(b)"), ("https://example.com/c", "https://example.com/c")],
            spans.OfType<Span.Link>().Select(link => (link.Text, link.Url)));
        // Only web addresses become links.
        Assert.Empty(MessageFormat.Spans("[x](javascript:alert)").OfType<Span.Link>());
    }

    [Theory]
    [InlineData("```python\nprint(1)\n```", "python", ".py")]
    [InlineData("```c++\nint a;\n```", "c++", ".cpp")]
    [InlineData("```HTML\n<b>\n```", "html", ".html")]
    [InlineData("```\nplain\n```", "", ".txt")]
    public void A_code_block_knows_its_language_and_the_file_it_becomes(string text, string language, string extension)
    {
        var code = Assert.IsType<Block.Code>(Assert.Single(MessageFormat.Blocks(text)));
        Assert.Equal((language, extension), (code.Language, CodeFileNames.Extension(code.Language)));
        Assert.DoesNotContain("```", code.Text);
    }

    [Fact]
    public void The_latest_turns_changes_are_what_it_wrote_and_nothing_older_or_failed()
    {
        static CodeLine.Command Write(string id, string path, bool? ok, params string[] lines) =>
            new(id, "write_file", path, ok, Diff: [new DiffLine(DiffKind.File, path), .. lines.Select(line => new DiffLine(DiffKind.Added, line))]);
        var changes = TurnChanges.Of([
            new CodeLine.User("one"), Write("1", "old.txt", true, "x"),
            new CodeLine.User("two"), Write("2", "a.txt", true, "1", "2"), Write("3", "b.txt", false, "no"),
            new CodeLine.Command("4", "edit_file", "a.txt", true, Diff: [new DiffLine(DiffKind.File, "a.txt"), new DiffLine(DiffKind.Same, "1"), new DiffLine(DiffKind.Removed, "2"), new DiffLine(DiffKind.Added, "3")]),
        ]);
        var file = Assert.Single(changes);
        Assert.Equal(("a.txt", 3, 1), (file.Path, file.Added, file.Removed));
        Assert.EndsWith("- 2\n+ 3", file.Text);
        Assert.Empty(TurnChanges.Of([]));
    }

    [Fact]
    public void A_turn_that_waits_for_the_person_says_only_that()
    {
        var timeline = new ChatTimeline(1, Permissions: [new PermissionRequest("p", "write_file")]);
        Assert.Equal(Loc.T("chat.waiting_for_you"), ThinkingPhase.Of(timeline, name => name, DateTimeOffset.UnixEpoch).Text);
        Assert.NotEqual(Loc.T("chat.waiting_for_you"), ThinkingPhase.Of(new ChatTimeline(1), name => name, DateTimeOffset.UnixEpoch).Text);
    }

    [Fact]
    public void The_suggested_provider_has_a_page_to_get_a_key()
    {
        Assert.Equal("aistudio.google.com", ProviderKeyPages.Of(ProviderKeyPages.First)?.Host);
        Assert.NotNull(ProviderKeyPages.Of(" OpenAI "));
        Assert.Null(ProviderKeyPages.Of("mock"));
        Assert.Null(ProviderKeyPages.Of(null));
    }
}
