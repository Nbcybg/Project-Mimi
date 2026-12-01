using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>Skill revisions, "try this skill" and the skills of MCP servers, as the hub page asks for them.</summary>
public class SkillVersionsTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Frame(EntityDef list, string label, JsonElement item, JsonObject? input = null) =>
        Element(list.Actions!.Single(action => action.Label.StartsWith(label, StringComparison.Ordinal)).Frame(item, input ?? [])!);

    private static bool Offers(EntityDef list, string label, JsonElement item) =>
        list.Actions!.Single(action => action.Label.StartsWith(label, StringComparison.Ordinal)).When is not { } when || when(item);

    [Fact]
    public void A_skill_says_it_has_an_update_and_keeps_what_only_the_server_knows_out_of_a_save()
    {
        var row = Element("""{"name":"storyteller","description":"x","model":"","tools":[],"body":"#","examples":["เริ่มเรื่อง"],"version":"2","revision":3,"builtinUpdate":true}""");
        Assert.Equal("⬆ แอปมีรุ่นใหม่ของ skill นี้ · v2 · ประวัติ 3 รุ่น · x", Catalog.Skills.Subtitle!(row));
        Assert.True(Offers(Catalog.Skills, "ใช้รุ่นใหม่", row));
        Assert.True(Offers(Catalog.Skills, "ดูประวัติรุ่น", row));
        var plain = Element("""{"name":"song","description":"x"}""");
        Assert.False(Offers(Catalog.Skills, "ใช้รุ่นใหม่", plain));
        Assert.False(Offers(Catalog.Skills, "ดูประวัติรุ่น", plain));

        var save = Element(Catalog.Skills.Save!(row.Obj(), "storyteller")).GetProperty("skill");
        foreach (var key in new[] { "version", "revision", "builtinUpdate", "mcpServer", "builtin", "files" }) Assert.False(save.TryGetProperty(key, out _), key);
        Assert.Equal("เริ่มเรื่อง", save.GetProperty("examples")[0].GetString());

        var keep = Frame(Catalog.Skills, "คงฉบับของฉัน", row);
        Assert.True(keep.GetProperty("keep").GetBoolean());
        var restore = Frame(Catalog.Skills, "กลับไปใช้รุ่น", row, new JsonObject { ["revision"] = 2 });
        Assert.Equal(("skill-restore", 2), (restore.GetProperty("type").GetString(), restore.GetProperty("revision").GetInt32()));
    }

    [Fact]
    public void Trying_a_skill_sends_the_agent_and_only_an_example_that_was_typed()
    {
        var row = Element("""{"name":"poem"}""");
        var empty = Frame(Catalog.Skills, "ลองใช้", row, new JsonObject { ["agent"] = "mimi", ["example"] = "" });
        Assert.Equal("mimi", empty.GetProperty("agent").GetString());
        Assert.False(empty.TryGetProperty("example", out var none) && none.ValueKind == JsonValueKind.String);
        var typed = Frame(Catalog.Skills, "ลองใช้", row, new JsonObject { ["agent"] = "mimi", ["example"] = "กลอนฝน" });
        Assert.Equal("กลอนฝน", typed.GetProperty("example").GetString());
    }

    [Fact]
    public void An_mcp_skill_is_approved_with_what_was_on_the_screen()
    {
        var offered = Element("""{"id":"lib skill://x/SKILL.md","server":"lib","serverTitle":"คลัง","uri":"skill://x/SKILL.md","name":"x","description":"d","state":"available","fileCount":2,"manifest":"abc","files":[],"requestedTools":["run_shell"],"untrusted":true}""");
        Assert.Equal("○ x", Catalog.McpSkills.Title(offered));
        var approve = Frame(Catalog.McpSkills, "อนุมัติ", offered);
        Assert.Equal(("mcp-skill-approve", "lib", "abc"), (approve.GetProperty("type").GetString(), approve.GetProperty("server").GetString(), approve.GetProperty("manifest").GetString()));
        Assert.True(Offers(Catalog.McpSkills, "อนุมัติ", offered));
        Assert.False(Offers(Catalog.McpSkills, "ยกเลิก", offered));

        JsonElement In(string state)
        {
            var copy = offered.Obj();
            copy["state"] = state;
            return Element(copy.ToJsonString());
        }
        Assert.False(Offers(Catalog.McpSkills, "อนุมัติ", In("blocked")));
        Assert.False(Offers(Catalog.McpSkills, "อนุมัติ", In("approved")));
        Assert.True(Offers(Catalog.McpSkills, "ยกเลิก", In("approved")));
        Assert.True(Offers(Catalog.McpSkills, "อนุมัติ", In("changed")));
        Assert.StartsWith("⬆", Catalog.McpSkills.Title(In("changed")));
    }

    [Fact]
    public void A_suggested_request_never_replaces_what_the_person_typed()
    {
        var chat = new ChatViewModel(new MimiSession(new HttpClient(), new QueueDispatcher(), "1.0", () => new FakeSocket()));
        Assert.True(chat.Suggest("/poem กลอนฝน"));
        Assert.Equal("/poem กลอนฝน", chat.Draft);
        chat.Draft = "พิมพ์ค้างไว้";
        Assert.False(chat.Suggest("/poem อื่น"));
        Assert.Equal("พิมพ์ค้างไว้", chat.Draft);
    }
}
