using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>
/// นำเข้า OpenAPI และ n8n/Make/Zapier: ฟอร์มไม่ให้แปะ JSON ทั้งก้อนอีก แต่เปิด FileOpenPicker
/// (แผน 2026-12-05 ข้อ 4.3) — core ยังรับเฉพาะเนื้อหา JSON ไม่รับ URL สำหรับสองงานนี้
/// </summary>
public sealed class ImportPickerTests
{
    [Fact]
    public void The_openapi_import_picks_a_file_instead_of_pasting_json()
    {
        var actions = Catalog.ImportedConnectors.Actions!;
        var preview = actions.Single(action => action.Reply == "connector-import-report" && action.PickFile == ".json" && action.Frame(default, new System.Text.Json.Nodes.JsonObject())!.Contains("connector-import-preview"));
        var save = actions.Single(action => action.Reply == "connector-import-report" && action.PickFile == ".json" && action.Frame(default, new System.Text.Json.Nodes.JsonObject())!.Contains("connector-import-save"));
        foreach (var action in new[] { preview, save })
        {
            Assert.NotNull(action.Ask);
            Assert.DoesNotContain(action.Ask!, field => field.Path == "source");
            Assert.DoesNotContain(action.Ask!, field => field.Kind == FieldKind.Multiline);
        }
        Assert.Contains(save.Ask!, field => field.Path == "replace" && field.Kind == FieldKind.Bool);
    }

    [Fact]
    public void The_n8n_make_zapier_import_picks_a_file_into_the_json_answer()
    {
        var action = Catalog.Workflows.Actions!.Single(action => action.Reply == "workflow-import");
        Assert.Equal(".json", action.PickFile);
        Assert.Equal("json", action.PickInto);
        Assert.DoesNotContain(action.Ask!, field => field.Path == "json");
        Assert.Contains(action.Ask!, field => field.Path == "source");
        Assert.Contains(action.Ask!, field => field.Path == "agent");
        Assert.Contains(action.Ask!, field => field.Path == "save");
        // เฟรมยังรับ JSON ที่อ่านจากไฟล์เป็นข้อความเหมือนเดิม
        var frame = action.Frame(default, new System.Text.Json.Nodes.JsonObject
        {
            ["source"] = "n8n", ["agent"] = "mimi", ["json"] = """{"nodes":[]}""", ["save"] = false,
        });
        Assert.Contains("\"type\":\"workflow-import-n8n\"", frame);
        Assert.Contains("\"json\":\"{\\\"nodes\\\":[]}\"", frame);
    }
}
