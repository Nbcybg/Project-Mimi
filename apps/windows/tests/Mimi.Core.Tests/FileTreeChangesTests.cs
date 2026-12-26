using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>The Files tab's live update is decided here: which children go and come (and where), and which paths the watcher ignores.</summary>
public class FileTreeChangesTests
{
    private static TreeChild File(string name) => new(name, false);
    private static TreeChild Dir(string name) => new(name, true);

    [Fact]
    public void An_added_file_is_inserted_at_its_place()
    {
        var diff = FileTreeChanges.Diff([File("a.txt"), File("b.txt")], [File("b.txt"), File("a.txt"), File("c.txt")]);
        Assert.Empty(diff.Removals);
        Assert.Equal([new TreeStep(2, File("c.txt"))], diff.Inserts);
    }

    [Fact]
    public void Removals_go_from_the_highest_index_down()
    {
        var diff = FileTreeChanges.Diff([File("a.txt"), File("b.txt"), File("c.txt")], [File("b.txt")]);
        Assert.Empty(diff.Inserts);
        Assert.Equal([new TreeStep(2, File("c.txt")), new TreeStep(0, File("a.txt"))], diff.Removals);
    }

    [Fact]
    public void A_rename_is_a_removal_and_an_insert()
    {
        var diff = FileTreeChanges.Diff([File("old.txt")], [File("new.txt")]);
        Assert.Equal([new TreeStep(0, File("old.txt"))], diff.Removals);
        Assert.Equal([new TreeStep(0, File("new.txt"))], diff.Inserts);
    }

    [Fact]
    public void A_file_replaced_by_a_folder_of_the_same_name_goes_and_comes_back()
    {
        var diff = FileTreeChanges.Diff([File("thing")], [Dir("thing")]);
        Assert.Equal([new TreeStep(0, File("thing"))], diff.Removals);
        Assert.Equal([new TreeStep(0, Dir("thing"))], diff.Inserts);
    }

    [Fact]
    public void Folders_come_first_then_names_and_inserts_use_the_final_index()
    {
        var diff = FileTreeChanges.Diff([Dir("src"), File("a.txt")], [File("z.txt"), Dir("tests"), File("a.txt"), Dir("src")]);
        Assert.Empty(diff.Removals);
        Assert.Equal([new TreeStep(1, Dir("tests")), new TreeStep(3, File("z.txt"))], diff.Inserts);
    }

    [Fact]
    public void Applying_the_steps_rebuilds_the_listing()
    {
        List<TreeChild> tree = [Dir("docs"), Dir("src"), File("a.txt"), File("b.txt")];
        var diff = FileTreeChanges.Diff(tree, [File("c.txt"), Dir("src"), File("a.txt"), Dir("tests")]);
        foreach (var removal in diff.Removals) tree.RemoveAt(removal.Index);
        foreach (var insert in diff.Inserts) tree.Insert(insert.Index, insert.Child);
        Assert.Equal([Dir("src"), Dir("tests"), File("a.txt"), File("c.txt")], tree);
    }

    [Fact]
    public void Thai_names_are_matched_by_their_whole_name()
    {
        var diff = FileTreeChanges.Diff([File("ไฟล์.txt")], [File("ไฟล์.txt"), Dir("โฟลเดอร์")]);
        Assert.Empty(diff.Removals);
        // A folder comes first whatever its name, so this does not depend on the machine's collation.
        Assert.Equal([new TreeStep(0, Dir("โฟลเดอร์"))], diff.Inserts);
    }

    [Fact]
    public void A_Thai_rename_goes_and_comes_back()
    {
        var diff = FileTreeChanges.Diff([File("ไฟล์เก่า.txt")], [File("ไฟล์ใหม่.txt")]);
        Assert.Equal([new TreeStep(0, File("ไฟล์เก่า.txt"))], diff.Removals);
        Assert.Equal([new TreeStep(0, File("ไฟล์ใหม่.txt"))], diff.Inserts);
    }

    [Theory]
    [InlineData("node_modules\\x", true)]
    [InlineData("node_modules/x", true)]
    [InlineData("C:\\repo\\node_modules", true)]
    [InlineData("C:\\repo\\node_modules\\pkg\\index.js", true)]
    [InlineData(".git\\objects\\ab", true)]
    [InlineData("C:\\repo\\.git", true)]
    [InlineData("my_node_modules", false)]
    [InlineData("C:\\repo\\my_node_modules\\x", false)]
    [InlineData("notes\\node_modules.md", false)]
    [InlineData("C:\\repo\\.github\\workflows", false)]
    public void Only_whole_folder_names_are_ignored(string path, bool ignored) =>
        Assert.Equal(ignored, FileTreeChanges.Ignored(path));
}
