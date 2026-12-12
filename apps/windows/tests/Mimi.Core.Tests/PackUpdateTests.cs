using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>Pack updates, the remote catalog's signature and "try this pack", as the hub page asks for them.</summary>
public class PackUpdateTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static EntityAction Action(string label) => Catalog.Packs.Actions!.Single(action => action.Label.StartsWith(label, StringComparison.Ordinal));

    [Fact]
    public void A_pack_with_a_newer_release_says_so_and_offers_to_show_the_changes_first()
    {
        var row = Element("""{"id":"kit","version":"1.0.0","updateVersion":"1.2.0","installedAt":"2026-01-01","description":"d","examples":[{"agent":"a","prompt":"p"}]}""");
        Assert.StartsWith("⬆ มีรุ่น 1.2.0 · ติดตั้งแล้ว", Catalog.Packs.Subtitle!(row));
        Assert.True(Action("อัปเดต (ดูก่อน").When!(row));
        Assert.Equal("""{"type":"pack-update-preview","id":"kit"}""", Action("อัปเดต (ดูก่อน").Frame(row, [])!);
        Assert.True(Action("ลองใช้แพ็กนี้").When!(row));
        var plain = Element("""{"id":"kit","version":"1.0.0","description":"d"}""");
        Assert.False(Action("อัปเดต (ดูก่อน").When!(plain));
        Assert.False(Action("ลองใช้แพ็กนี้").When!(plain));
    }

    [Fact]
    public void Applying_sends_the_same_release_with_the_digest_that_was_shown_and_never_after_a_refusal()
    {
        const string preview = """{"type":"pack-update-preview","source":"{\"id\":\"kit\"}"}""";
        var apply = Element(Catalog.ApplyPackUpdate(preview, Element("""{"ok":true,"action":"preview","report":{"digest":"abc"}}"""))!);
        Assert.Equal(("pack-update", "abc", "{\"id\":\"kit\"}"), (apply.GetProperty("type").GetString(), apply.GetProperty("digest").GetString(), apply.GetProperty("source").GetString()));
        Assert.Null(Catalog.ApplyPackUpdate(preview, Element("""{"ok":false,"action":"preview","report":{"digest":"abc"}}""")));
        Assert.Null(Catalog.ApplyPackUpdate(preview, Element("""{"ok":true,"action":"update","report":{"digest":"abc"}}""")));
        Assert.Null(Catalog.ApplyPackUpdate(preview, Element("""{"ok":true,"action":"preview"}""")));
    }

    [Fact]
    public void The_remote_catalog_is_described_only_when_there_is_one()
    {
        Assert.Equal("", Catalog.PackCatalogNote(Element("""{"configured":false,"signed":false}""")));
        Assert.Equal("", Catalog.PackCatalogNote(default));
        Assert.Contains("ลายเซ็นถูกต้อง (ชุดที่ 7)", Catalog.PackCatalogNote(Element("""{"configured":true,"signed":true,"host":"packs.example","serial":7}""")));
        Assert.Contains("ไม่มีลายเซ็น", Catalog.PackCatalogNote(Element("""{"configured":true,"signed":false,"host":"packs.example"}""")));
        Assert.Contains("the signature does not match", Catalog.PackCatalogNote(Element("""{"configured":true,"signed":false,"error":"the signature does not match"}""")));
    }
}
