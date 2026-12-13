using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public sealed class SlashAndCapabilityTests
{
    private static List<JsonElement> Items(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().Select(item => item.Clone()).ToList();

    [Fact]
    public void Names_that_start_with_the_letters_come_first_and_ready_before_not_ready()
    {
        var found = SlashMenu.Filter(
        [
            new SlashItem(SlashKind.Skill, "resummary", ""),
            new SlashItem(SlashKind.Skill, "summit", "", Ready: false),
            new SlashItem(SlashKind.Skill, "summarize", ""),
        ], "sum");

        Assert.Equal(["summarize", "summit", "resummary"], found.Select(item => item.Name));
    }

    [Theory]
    [InlineData("@sr", 3, 1, "sr")]
    [InlineData("ดู @src/a", 9, 4, "src/a")]
    [InlineData("แก้@", 4, 4, "")]
    public void An_at_sign_starts_a_file_name(string text, int caret, int start, string typed) =>
        Assert.Equal((start, typed), SlashMenu.FileTyping(text, caret));

    [Theory]
    [InlineData("me@host", 7)]
    [InlineData("@a b", 4)]
    public void Other_text_is_no_file_name(string text, int caret) => Assert.Null(SlashMenu.FileTyping(text, caret));

    [Fact]
    public void Files_whose_own_name_starts_with_the_letters_come_first()
    {
        var found = SlashMenu.Files([@"docs\the-app.md", @"src\app.ts", @"src\other.ts"], "app");

        Assert.Equal(["src/app.ts", "docs/the-app.md"], found.Select(item => item.Name));
    }

    [Fact]
    public void A_skill_is_used_on_off_or_only_installed()
    {
        var skills = Items("""[{"name":"used"},{"name":"mine"},{"name":"other"},{"name":"off"},{"name":"stored"}]""");
        var calls = new[] { new ToolCallSeen("use_skill", """{"name":"used"}"""), new ToolCallSeen("use_skill", "Use skill stored") };

        var states = Capabilities.Of(skills, [], ["mine", "off", "used"], [], calls, ["skill:off"])
            .Where(item => item.Kind == CapabilityKind.Skill)
            .ToDictionary(item => item.Name, item => item.State);

        Assert.Equal(CapabilityState.Used, states["used"]);
        Assert.Equal(CapabilityState.Used, states["stored"]);
        Assert.Equal(CapabilityState.On, states["mine"]);
        Assert.Equal(CapabilityState.Off, states["off"]);
        Assert.Equal(CapabilityState.Available, states["other"]);
    }

    [Fact]
    public void Connectors_show_when_connected_given_or_used_and_their_tools_are_not_listed_twice()
    {
        var connectors = Items("""[{"key":"mail","label":"Mail","operations":[{"key":"send"}]},{"key":"crm","label":"CRM","operations":[{"key":"find"}]},{"key":"idle","label":"Idle","operations":[{"key":"go"}]}]""");
        var connections = Items("""[{"connector":"crm","connected":true}]""");

        var found = Capabilities.Of([], [], [], ["mail_send"], [], connectors: connectors, connections: connections);

        Assert.Equal([("CRM", CapabilityState.Available), ("Mail", CapabilityState.Off)],
            found.Where(item => item.Kind == CapabilityKind.Connector).OrderBy(item => item.Name).Select(item => (item.Name, item.State)));
        Assert.DoesNotContain(found, item => item.Kind == CapabilityKind.Tool);
    }

    [Fact]
    public void A_dropped_file_never_overwrites_one_already_there()
    {
        var folder = Directory.CreateTempSubdirectory("mimi-drop").FullName;
        try
        {
            var source = Path.Combine(folder, "from", "a.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "new");
            var target = Directory.CreateDirectory(Path.Combine(folder, "to")).FullName;
            File.WriteAllText(Path.Combine(target, "a.txt"), "old");

            FileDrop.CopyInto(source, target);

            Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.txt")));
            Assert.Equal(2, Directory.GetFiles(target).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
