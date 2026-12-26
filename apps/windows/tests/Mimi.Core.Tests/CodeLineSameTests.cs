using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

public class CodeLineSameTests
{
    private static CodeLine.Command Edit(string added, bool? ok = true) =>
        new("c1", "edit_file", "edit_file a.txt", ok, "done", [new DiffLine(DiffKind.File, "a.txt"), new DiffLine(DiffKind.Added, added)]);

    [Fact]
    public void A_stored_command_read_twice_is_the_same_line_though_its_diff_is_another_list()
    {
        Assert.NotEqual<CodeLine>(Edit("x"), Edit("x"));
        Assert.True(CodeLine.Same(Edit("x"), Edit("x")));
    }

    [Fact]
    public void Another_diff_state_or_text_is_another_line()
    {
        Assert.False(CodeLine.Same(Edit("x"), Edit("y")));
        Assert.False(CodeLine.Same(Edit("x"), Edit("x", ok: null)));
        Assert.False(CodeLine.Same(new CodeLine.Reply("a"), new CodeLine.Reply("ab")));
        Assert.False(CodeLine.Same(new CodeLine.Reply("a"), new CodeLine.User("a")));
        Assert.True(CodeLine.Same(new CodeLine.Reply("a"), new CodeLine.Reply("a")));
    }
}
