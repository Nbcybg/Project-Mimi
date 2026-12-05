using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>
/// Hub → แพ็ก: แพ็กมาจากไฟล์ที่เลือกเองหรือลิงก์ https (core ดาวน์โหลดและตรวจ sha256 ให้)
/// — ไม่ต้องคัดลอกเนื้อหา JSON มาวางอีก (feature-inventory #5, แผนรอบ 17 ข้อ 1.2)
/// </summary>
public sealed class PackLinkTests
{
    private static string TypeOf(string? frame) =>
        frame is null ? "" : JsonDocument.Parse(frame).RootElement.GetProperty("type").GetString() ?? "";

    private static EntityAction Link(IReadOnlyList<EntityAction> actions, string type) =>
        actions.Single(action => action.Ask?.Any(field => field.Path == "url") == true && TypeOf(action.Frame(default, new JsonObject { ["url"] = "https://example.com/p.json" })) == type);

    [Fact]
    public void A_pack_installs_from_a_file_the_person_picks()
    {
        var actions = Catalog.Packs.Actions!;
        // สองปุ่มเดิม (ติดตั้ง / ตรวจไฟล์) เปลี่ยนจากช่องแปะ JSON เป็น FileOpenPicker (อัปเดตจากไฟล์ก็ด้วย)
        Assert.Equal(3, actions.Count(action => action.PickFile == ".json" && action.Ask is null));
        var install = actions.Single(action => action.PickFile == ".json" && TypeOf(action.Frame(default, new JsonObject { ["source"] = "{}" })) == "pack-install");
        var check = actions.Single(action => action.PickFile == ".json" && TypeOf(action.Frame(default, new JsonObject { ["source"] = "{}" })) == "pack-preview");
        Assert.Equal("pack-report", install.Reply);
        Assert.Equal("pack-report", check.Reply);
        // อัปเดตจากไฟล์ใหม่ก็เลือกไฟล์เช่นกัน
        var update = actions.Single(action => action.PickFile == ".json" && TypeOf(action.Frame(default, new JsonObject { ["source"] = "{}" })) == "pack-update-preview");
        Assert.Equal("pack-update-report", update.Reply);
        // ไม่มีช่อง "แปะเนื้อหา JSON" เหลืออยู่แล้ว
        Assert.DoesNotContain(actions, action => action.Ask?.Any(field => field.Path == "source") == true);
    }

    [Fact]
    public void A_pack_installs_or_is_checked_from_an_https_link_with_an_optional_hash()
    {
        var actions = Catalog.Packs.Actions!;
        var install = Link(actions, "pack-install");
        var check = Link(actions, "pack-preview");
        var update = Link(actions, "pack-update-preview");
        Assert.Equal("pack-report", install.Reply);
        Assert.Equal("pack-report", check.Reply);
        Assert.Equal("pack-update-report", update.Reply);

        // sha256 ที่พิมพ์มาถูกส่งไป; เว้นว่าง = ไม่มีฟิลด์นั้น (core ไม่ตรวจ แต่ยังเตือนผู้ใช้ในฟอร์ม)
        var withHash = install.Frame(default, new JsonObject { ["url"] = "https://example.com/p.json", ["sha256"] = "abc123" });
        Assert.Contains("\"type\":\"pack-install\"", withHash);
        Assert.Contains("\"url\":\"https://example.com/p.json\"", withHash);
        Assert.Contains("\"sha256\":\"abc123\"", withHash);
        var withoutHash = install.Frame(default, new JsonObject { ["url"] = "https://example.com/p.json" });
        Assert.DoesNotContain("sha256", withoutHash);

        // ฟอร์มบอกว่าลิงก์ต้องเป็น https และช่อง sha256 ไม่บังคับ
        Assert.Contains(install.Ask!, field => field.Path == "url" && field.Hint is { Length: > 0 });
        Assert.Contains(install.Ask!, field => field.Path == "sha256" && field.Hint is { Length: > 0 });
    }

    [Fact]
    public void The_pack_page_offers_the_link_actions()
    {
        Loc.Set("en");
        try
        {
            var labels = Catalog.Packs.Actions!.Select(action => action.Label).ToList();
            Assert.Contains("Install from a link (https)", labels);
            Assert.Contains("Check a pack link before installing", labels);
            Assert.Contains("Update from a link (https)", labels);
        }
        finally
        {
            Loc.Set(Loc.DefaultLanguage);
        }
    }
}
