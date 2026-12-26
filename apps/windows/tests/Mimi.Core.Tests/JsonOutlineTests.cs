using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>Reading a tool row's input or output as JSON: the tree, the text inside a string, and the cap.</summary>
public class JsonOutlineTests
{
    [Fact]
    public void An_object_becomes_a_tree_of_its_fields_in_order()
    {
        var outline = JsonOutline.Parse("""{"name":"mimi","rounds":3,"ok":true,"none":null}""");
        Assert.True(outline.IsJson);
        var root = outline.Root!;
        Assert.Equal(JsonKind.Object, root.Kind);
        Assert.Equal(["name", "rounds", "ok", "none"], root.Children.Select(child => child.Key));
        Assert.Equal(JsonKind.String, root.Children[0].Kind);
        Assert.Equal("mimi", root.Children[0].Text);
        Assert.Equal(JsonKind.Number, root.Children[1].Kind);
        Assert.Equal("3", root.Children[1].Text);
        Assert.Equal(JsonKind.Bool, root.Children[2].Kind);
        Assert.Equal(JsonKind.Null, root.Children[3].Kind);
        Assert.Equal("{4}", root.Shape);
    }

    [Fact]
    public void An_array_becomes_a_tree_of_its_items_without_keys()
    {
        var outline = JsonOutline.Parse("""[1,"two",{"three":3}]""");
        Assert.True(outline.IsJson);
        var root = outline.Root!;
        Assert.Equal(JsonKind.Array, root.Kind);
        Assert.Equal(3, root.Children.Count);
        Assert.All(root.Children, child => Assert.Equal("", child.Key));
        Assert.Equal(JsonKind.Object, root.Children[2].Kind);
        Assert.Equal("[3]", root.Shape);
    }

    [Fact]
    public void A_nested_document_keeps_its_paths_and_the_first_two_levels_are_open_by_default()
    {
        var outline = JsonOutline.Parse("""{"a":{"b":[1,{"c":true}]}}""");
        var root = outline.Root!;
        var a = root.Children.Single();
        var b = a.Children.Single();
        Assert.Equal("0", root.Path);
        Assert.Equal("0.0", a.Path);
        Assert.Equal("0.0.0", b.Path);
        Assert.Equal("0.0.0.1.0", b.Children[1].Children.Single().Path);

        Assert.True(JsonOutline.OpenByDefault(0));
        Assert.True(JsonOutline.OpenByDefault(1));
        Assert.False(JsonOutline.OpenByDefault(2));

        // Opened by default: the root and its children. The array at depth 2 stays folded.
        var (rows, cut) = JsonOutline.Rows(root, (_, depth) => JsonOutline.OpenByDefault(depth));
        Assert.False(cut);
        Assert.Equal(["{1}", "a: {1}", "b: [2]"], rows.Select(row => $"{row.Node.Label}{row.Node.Shape}{row.Text}"));
        Assert.Equal([0, 1, 2], rows.Select(row => row.Depth));
        // Opened by hand, its items show too (the object in it stays folded at depth 4).
        var (all, _) = JsonOutline.Rows(root, (_, depth) => depth < 3);
        Assert.Equal(["{1}", "a: {1}", "b: [2]", "1", "{1}"], all.Select(row => $"{row.Node.Label}{row.Node.Shape}{row.Text}"));
    }

    [Fact]
    public void A_json_string_holding_json_is_read_as_the_json_it_holds()
    {
        var outline = JsonOutline.Parse("""  "{\"a\":[1,2]}"  """);
        Assert.True(outline.IsJson);
        Assert.Equal(JsonKind.Object, outline.Root!.Kind);
        Assert.Equal(JsonKind.Array, outline.Root.Children.Single().Kind);
        // The raw text stays as it came (the copy button copies it).
        Assert.StartsWith("  \"", outline.Raw);
    }

    [Fact]
    public void Text_that_is_not_json_stays_text()
    {
        foreach (var raw in new[] { "read a.txt", "{oops", "[1,2", "", "42", "\"just words\"", "null" })
        {
            var outline = JsonOutline.Parse(raw);
            Assert.False(outline.IsJson);
            Assert.Equal(raw, outline.Raw);
        }
    }

    [Fact]
    public void A_very_long_part_draws_up_to_the_cap_and_says_it_was_cut()
    {
        var items = string.Join(",", Enumerable.Range(0, 20_000).Select(i => $"\"item {i}\""));
        var outline = JsonOutline.Parse($"[{items}]");
        Assert.True(outline.IsJson);
        var (rows, cut) = JsonOutline.Rows(outline.Root!, (_, depth) => JsonOutline.OpenByDefault(depth));
        Assert.True(cut);
        Assert.True(rows.Count > 0 && rows.Count < 20_000);
        Assert.True(rows.Sum(row => row.Node.Label.Length + row.Node.Shape.Length + row.Text.Length + 1) <= JsonOutline.Limit);
        // Everything is drawn with no cap: the whole array.
        var (all, whole) = JsonOutline.Rows(outline.Root!, (_, depth) => JsonOutline.OpenByDefault(depth), int.MaxValue);
        Assert.False(whole);
        Assert.Equal(20_001, all.Count);
    }

    [Fact]
    public void Cut_keeps_short_text_and_marks_what_it_cuts()
    {
        Assert.Equal(("short", false), JsonOutline.Cut("short", 10));
        Assert.Equal(("0123456789…", true), JsonOutline.Cut("0123456789abc", 10));
        Assert.Equal(("anything", false), JsonOutline.Cut("anything", int.MaxValue));
    }

    [Fact]
    public void Empty_containers_are_drawn_as_written()
    {
        Assert.Equal("{}", JsonOutline.Parse("{}").Root!.Shape);
        Assert.Equal("[]", JsonOutline.Parse("[]").Root!.Shape);
    }
}
