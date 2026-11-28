using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>
/// Skills in and out of the hub: SKILL.md parsed from a file the person picks (Mimi's format or
/// Claude's), the file built back for sharing, the .json of a whole hub — and the list's new
/// behaviour: bundled files show in the subtitle, the .zip action appears, a built-in is never deleted.
/// </summary>
public class SkillFilesTests
{
    private static JsonElement Skill(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void A_skill_markdown_is_parsed_back_into_a_hub_draft()
    {
        const string text = """
            ---
            name: song-writer
            description: "เขียนเพลงจากเรื่องเล่า"
            model: creative
            tools:
              - read_memory
              - web_search
            ---
            # เขียนเพลง
            1. ถามเรื่องที่จะเขียน
            """;
        var draft = Skills.ParseMarkdown(text, "song-writer.md")!;
        Assert.Equal("song-writer", draft.Str("name"));
        Assert.Equal("เขียนเพลงจากเรื่องเล่า", draft.Str("description"));
        Assert.Equal("creative", draft.Str("model"));
        Assert.Equal(["read_memory", "web_search"], draft["tools"]!.AsArray().Select(tool => tool!.GetValue<string>()));
        Assert.StartsWith("# เขียนเพลง", draft.Str("body"));
    }

    [Fact]
    public void Claude_skills_with_allowed_tools_import_as_theirs()
    {
        const string text = """
            ---
            name: processing-pdfs
            description: Extract text from PDFs
            allowed-tools:
              - read_file
            ---
            Extract with pdfplumber.
            """;
        var draft = Skills.ParseMarkdown(text, "processing-pdfs.md")!;
        Assert.Equal("processing-pdfs", draft.Str("name"));
        Assert.Equal(["read_file"], draft["tools"]!.AsArray().Select(tool => tool!.GetValue<string>()));
    }

    [Fact]
    public void A_name_comes_from_the_file_and_the_description_from_the_first_line()
    {
        var draft = Skills.ParseMarkdown("เขียนเพลงตามคำขอ\n- ก่อนนอน", "My Song Skill.md")!;
        Assert.Equal("my-song-skill", draft.Str("name"));
        Assert.Equal("เขียนเพลงตามคำขอ", draft.Str("description"));
        // A file with neither a name to use nor instructions to say is not a skill.
        Assert.Null(Skills.ParseMarkdown("---\ndescription: เอาไว้ทำอะไรสักอย่าง\n---\n", "SKILL.md"));
    }

    [Fact]
    public void A_skill_builds_back_into_the_same_file()
    {
        const string json = """{"name":"song-writer","description":"เขียนเพลง","model":"creative","tools":["read_memory"],"body":"1. ถามเรื่อง"}""";
        var text = Skills.BuildMarkdown(Skill(json));
        Assert.StartsWith("---\nname: song-writer\n", text);
        Assert.Contains("model: creative", text);
        Assert.Contains("tools:\n  - read_memory", text);
        Assert.EndsWith("---\n1. ถามเรื่อง\n", text);
        // What goes around comes around: the built file parses into the same draft.
        var draft = Skills.ParseMarkdown(text, "song-writer.md")!;
        Assert.Equal("song-writer", draft.Str("name"));
        Assert.Equal("creative", draft.Str("model"));
        Assert.Equal("1. ถามเรื่อง", draft.Str("body"));
    }

    [Fact]
    public void The_whole_hub_exports_as_one_json_and_comes_back()
    {
        const string mine = """{"name":"a","description":"x","model":"","tools":[],"body":"A"}""";
        const string builtin = """{"name":"workflow-builder","description":"x","model":"","tools":[],"body":"W","builtin":true}""";
        var packed = JsonDocument.Parse(Skills.BuildExportJson([Skill(mine), Skill(builtin)])).RootElement;
        Assert.Equal("mimi-skills", packed.GetProperty("kind").GetString());
        Assert.Equal(1, packed.GetProperty("version").GetInt32());
        var items = packed.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength()); // built-ins stay with the app
        Assert.Equal("a", items[0].GetProperty("name").GetString());
        var back = Skills.ParseJson(packed.GetRawText()).ToList();
        Assert.Single(back);
        Assert.Equal("a", back[0].Str("name"));
        Assert.Equal("A", back[0].Str("body"));
    }

    [Fact]
    public void The_list_shows_bundled_files_offers_the_zip_export_and_keeps_files_out_of_the_save()
    {
        const string withFiles = """{"name":"pdf","description":"แตกไฟล์ PDF","model":"","tools":[],"files":["references/forms.md","scripts/fill.py"],"body":"#"}""";
        const string plain = """{"name":"song","description":"เขียนเพลง","model":"","tools":[],"files":[],"body":"#"}""";
        var row = Skill(withFiles);
        Assert.Equal("2 ไฟล์ประกอบ · แตกไฟล์ PDF", Catalog.Skills.Subtitle!(row));
        Assert.Equal("เขียนเพลง", Catalog.Skills.Subtitle!(Skill(plain)));

        // A skill that bundles files exports as its folder; a flat one has no .zip action.
        var zip = Catalog.Skills.Actions!.Single(action => action.Label == "ส่งออก .zip");
        Assert.Equal(("/api/skill-archive/pdf", "pdf.zip"), zip.DownloadPath!(row));
        Assert.False(zip.When!(Skill(plain)));

        // The save frame carries the skill, never the read-only file list or the built-in flag.
        var edited = row.Obj();
        edited["description"] = "แก้";
        var save = JsonDocument.Parse(Catalog.Skills.Save!(edited, null)).RootElement;
        var skill = save.GetProperty("skill");
        Assert.Equal("pdf", skill.GetProperty("name").GetString());
        Assert.False(skill.TryGetProperty("files", out _));
        Assert.False(skill.TryGetProperty("builtin", out _));

        // A built-in skill is taken off agents, not deleted.
        Assert.False(Catalog.Skills.CanDelete!(Skill("""{"name":"workflow-builder","builtin":true}""")));
        Assert.True(Catalog.Skills.CanDelete!(Skill(plain)));
    }
}
