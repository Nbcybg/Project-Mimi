using System.Text.Json;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>The agent-CLI and local-model lists of the providers page: the core's <c>runtimes</c> frame, as RuntimeView / LocalServerView word it.</summary>
public sealed class RuntimeCatalogTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly JsonElement Reply = Element("""
    {"type":"runtimes",
     "runtimes":[
       {"id":"gemini","providerId":"gemini-cli","name":"Gemini CLI","installed":false,"pinnedVersion":"0.71.1","canInstall":true,"updateAvailable":false,"busy":false,"connected":false,"pathEnv":"MIMI_GEMINI_PATH","loginHint":"l","installHint":"i"},
       {"id":"qwen","providerId":"qwen-cli","name":"Qwen Code","installed":true,"source":"managed","path":"p","managedVersion":"0.1.0","pinnedVersion":"0.29.1","canInstall":true,"updateAvailable":true,"busy":false,"connected":true,"pathEnv":"MIMI_QWEN_PATH","loginHint":"l","installHint":"i"},
       {"id":"goose","providerId":"goose-cli","name":"goose","installed":true,"source":"system","path":"p","canInstall":false,"updateAvailable":false,"busy":false,"connected":false,"pathEnv":"MIMI_GOOSE_PATH","loginHint":"l","installHint":"i"},
       {"id":"codex","providerId":"codex-acp","name":"Codex","installed":false,"pinnedVersion":"2.12.1","canInstall":true,"updateAvailable":false,"busy":true,"connected":false,"pathEnv":"MIMI_CODEX_ACP_PATH","loginHint":"l","installHint":"i"}
     ],
     "local":[
       {"id":"ollama","name":"Ollama","baseURL":"http://127.0.0.1:11434/v1","running":true,"models":["a","b"],"connected":false,"changed":false},
       {"id":"lmstudio","name":"LM Studio","baseURL":"http://127.0.0.1:1234/v1","running":false,"models":[],"connected":true,"changed":false}
     ]}
    """);

    private static List<string> Offered(EntityDef def, JsonElement item) =>
        def.Actions!.Where(action => action.When?.Invoke(item) ?? true).Select(action => action.Label).ToList();

    private static string Frame(EntityDef def, JsonElement item, string label) =>
        def.Actions!.First(action => action.Label == label).Frame(item, [])!;

    [Fact]
    public void Each_runtime_offers_only_what_can_be_done_with_it()
    {
        var rows = Catalog.Runtimes.Items(Reply).ToDictionary(Catalog.Runtimes.Id);
        Assert.Equal(["ติดตั้งผ่าน Mimi"], Offered(Catalog.Runtimes, rows["gemini"]));
        Assert.Equal(["ดึงรายชื่อโมเดลใหม่", "อัปเดตเป็นเวอร์ชันใหม่", "ถอนตัวที่ Mimi ติดตั้ง", "ยกเลิกการเชื่อมต่อ"], Offered(Catalog.Runtimes, rows["qwen"]));
        Assert.Equal(["เชื่อมต่อ"], Offered(Catalog.Runtimes, rows["goose"]));
        Assert.Empty(Offered(Catalog.Runtimes, rows["codex"]));
        Assert.Contains("ติดตั้งผ่าน Mimi ได้ (0.71.1)", Catalog.Runtimes.Subtitle!(rows["gemini"]));
        Assert.Contains("กำลังติดตั้ง", Catalog.Runtimes.Subtitle!(rows["codex"]));

        Assert.Equal("""{"type":"runtime-install","id":"gemini"}""", Frame(Catalog.Runtimes, rows["gemini"], "ติดตั้งผ่าน Mimi"));
        Assert.Equal("""{"type":"runtime-connect","id":"goose"}""", Frame(Catalog.Runtimes, rows["goose"], "เชื่อมต่อ"));
        // Disconnecting removes the provider, which is named differently from the runtime.
        Assert.Equal("""{"type":"provider-remove","id":"qwen-cli"}""", Frame(Catalog.Runtimes, rows["qwen"], "ยกเลิกการเชื่อมต่อ"));
    }

    [Fact]
    public void Downloading_code_is_always_confirmed()
    {
        var downloads = Catalog.Runtimes.Actions!.Where(action => action.Label.StartsWith("ติดตั้ง", StringComparison.Ordinal) || action.Label.StartsWith("อัปเดต", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, downloads.Count);
        Assert.All(downloads, action => Assert.False(string.IsNullOrEmpty(action.Confirm)));
    }

    [Fact]
    public void The_Claude_component_installs_and_connects_in_one_confirmed_click()
    {
        JsonElement Claude(string state) => Element($$"""{"id":"claude-plan","providerId":"claude-subscription","name":"Claude","canInstall":true,"busy":false,"updateAvailable":false,{{state}}}""");
        var missing = Claude("\"installed\":false,\"connected\":false");
        Assert.Equal(["ติดตั้งและเชื่อมต่อ Claude"], Offered(Catalog.Runtimes, missing));
        Assert.Equal("{\"type\":\"runtime-install\",\"id\":\"claude-plan\",\"connect\":true}", Frame(Catalog.Runtimes, missing, "ติดตั้งและเชื่อมต่อ Claude"));
        // Installed but not signed in yet: the same button connects (nothing is downloaded twice).
        Assert.Equal(["ติดตั้งและเชื่อมต่อ Claude", "ถอนตัวที่ Mimi ติดตั้ง"], Offered(Catalog.Runtimes, Claude("\"installed\":true,\"connected\":false,\"managedVersion\":\"4.4.1\"")));
        // Connected before an update stopped shipping it: it can still be installed.
        Assert.Equal(["ติดตั้งและเชื่อมต่อ Claude", "ยกเลิกการเชื่อมต่อ"], Offered(Catalog.Runtimes, Claude("\"installed\":false,\"connected\":true")));
        Assert.Equal(["ยกเลิกการเชื่อมต่อ"], Offered(Catalog.Runtimes, Claude("\"installed\":true,\"connected\":true")));
        Assert.Contains("ไม่ใช่โอเพนซอร์ส", Catalog.Runtimes.Actions!.First(action => action.Label == "ติดตั้งและเชื่อมต่อ Claude").Confirm);
    }

    [Fact]
    public void A_found_local_server_can_be_connected_and_a_silent_one_only_disconnected()
    {
        var rows = Catalog.LocalServers.Items(Reply).ToDictionary(Catalog.LocalServers.Id);
        Assert.Equal(["เชื่อมต่อ"], Offered(Catalog.LocalServers, rows["ollama"]));
        Assert.Equal(["ยกเลิกการเชื่อมต่อ"], Offered(Catalog.LocalServers, rows["lmstudio"]));
        Assert.Equal("""{"type":"local-connect","id":"ollama"}""", Frame(Catalog.LocalServers, rows["ollama"], "เชื่อมต่อ"));
        Assert.Contains("2 โมเดล", Catalog.LocalServers.Subtitle!(rows["ollama"]));
        Assert.Contains("เชื่อมต่อไว้ แต่ตอนนี้ไม่ตอบ", Catalog.LocalServers.Subtitle!(rows["lmstudio"]));
    }

    [Fact]
    public void An_older_core_without_runtimes_leaves_the_lists_empty()
    {
        var empty = Element("""{"type":"runtimes"}""");
        Assert.Empty(Catalog.Runtimes.Items(empty));
        Assert.Empty(Catalog.LocalServers.Items(empty));
        Assert.Contains(Catalog.SettingsTabs, tab => tab.Key == "providers" && tab.Lists.Contains(Catalog.Runtimes) && tab.Lists.Contains(Catalog.LocalServers));
    }
}
