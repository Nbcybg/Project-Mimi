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

    [Fact]
    public void A_dropped_folder_with_a_dot_keeps_its_whole_name()
    {
        var folder = Directory.CreateTempSubdirectory("mimi-drop").FullName;
        try
        {
            var source = Path.Combine(folder, "from", "v1.2");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "inside.txt"), "new");
            var target = Directory.CreateDirectory(Path.Combine(folder, "to")).FullName;
            Directory.CreateDirectory(Path.Combine(target, "v1.2"));

            var placed = FileDrop.CopyInto(source, target);

            Assert.Equal(Path.Combine(target, "v1.2 (2)"), placed);
            Assert.Equal("new", File.ReadAllText(Path.Combine(placed, "inside.txt")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_dropped_dotfile_is_numbered_without_a_fake_extension()
    {
        var folder = Directory.CreateTempSubdirectory("mimi-drop").FullName;
        try
        {
            var source = Path.Combine(folder, "from", ".env");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "new");
            var target = Directory.CreateDirectory(Path.Combine(folder, "to")).FullName;
            File.WriteAllText(Path.Combine(target, ".env"), "old");

            var placed = FileDrop.CopyInto(source, target);

            Assert.Equal(Path.Combine(target, ".env (2)"), placed);
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, ".env")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_link_inside_a_copied_folder_is_not_followed()
    {
        var folder = Directory.CreateTempSubdirectory("mimi-drop").FullName;
        try
        {
            var outside = Directory.CreateDirectory(Path.Combine(folder, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            var source = Directory.CreateDirectory(Path.Combine(folder, "from", "proj")).FullName;
            File.WriteAllText(Path.Combine(source, "own.txt"), "own");
            var link = Path.Combine(source, "linked");
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = System.Diagnostics.Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            var target = Directory.CreateDirectory(Path.Combine(folder, "to")).FullName;

            var placed = FileDrop.CopyInto(source, target);

            Assert.Equal("own", File.ReadAllText(Path.Combine(placed, "own.txt")));
            Assert.False(Directory.Exists(Path.Combine(placed, "linked")));
            Assert.False(File.Exists(Path.Combine(placed, "linked", "secret.txt")));
        }
        finally
        {
            // Removing the junction itself first: a recursive delete would walk into its target.
            var link = Path.Combine(folder, "from", "proj", "linked");
            if (Directory.Exists(link))
            {
                using var remove = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c rmdir \"{link}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                })!;
                remove.WaitForExit();
            }
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
