using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>
/// Hub → Hook: ฟอร์มเดียวกับการ์ดต่อรายการ และ frame `hooks-save` ส่งเฉพาะช่องที่ชนิดนั้นใช้
/// (core ตรวจ `hooks.json` แบบ strict — ช่องว่างหรือช่องของชนิดอื่นจะทำให้บันทึกไม่ได้)
/// </summary>
public sealed class HooksCatalogTests
{
    [Fact]
    public void The_hub_has_a_hooks_tab_and_a_rows_form()
    {
        Loc.Set("en");
        try
        {
            Assert.Contains(Catalog.HubTabs, tab => tab.Key == "hooks" && tab.Lists.Any(list => list.Key == "hooks"));
            var def = Catalog.Hooks;
            Assert.Equal("""{"type":"hooks-list"}""", def.Load);
            Assert.Equal("hooks", def.Reply);
            Assert.True(def.Single);
            var rows = Assert.Single(def.Fields!);
            Assert.Equal("hooks", rows.Path);
            Assert.Equal(FieldKind.Rows, rows.Kind);
            Assert.Contains(rows.Children!, field => field.Path == "command" && field.ShowWhen is not null);
            Assert.Contains(rows.Children!, field => field.Path == "url" && field.ShowWhen is not null);
            Assert.Contains(rows.Children!, field => field.Path == "tool" && field.ShowWhen is not null);
        }
        finally
        {
            Loc.Set(Loc.DefaultLanguage);
        }
    }

    [Fact]
    public void Save_sends_only_the_fields_of_each_hooks_kind()
    {
        var def = Catalog.Hooks;
        var item = JsonNode.Parse("""
        {
          "hooks": [
            {"name":"log","event":"PreToolUse","matcher":"write_file","type":"shell","command":"node log.js","url":"https://ignored.example","enabled":true},
            {"event":"TurnEnd","type":"http","url":"https://example.com/hook","method":"POST","headers":{"x-a":"1"},"body":"hi","command":"ignored"},
            {"event":"PostToolUse","type":"mcp","tool":"mcp_notify_alert","input":{"text":"{{summary}}"},"timeoutMs":50},
            {"event":"SessionStart","type":"shell","command":"","matcher":""}
          ]
        }
        """)!.AsObject();
        var frame = JsonDocument.Parse(def.Save!(item, null)).RootElement;
        Assert.Equal("hooks-save", frame.GetProperty("type").GetString());
        var hooks = frame.GetProperty("hooks").EnumerateArray().ToList();
        Assert.Equal(4, hooks.Count);

        var shell = hooks[0];
        Assert.Equal("node log.js", shell.GetProperty("command").GetString());
        Assert.Equal("write_file", shell.GetProperty("matcher").GetString());
        Assert.False(shell.TryGetProperty("url", out _)); // ช่องของ http ไม่หลุดไปกับ shell

        var http = hooks[1];
        Assert.Equal("https://example.com/hook", http.GetProperty("url").GetString());
        Assert.Equal("POST", http.GetProperty("method").GetString());
        Assert.Equal("1", http.GetProperty("headers").GetProperty("x-a").GetString());
        Assert.False(http.TryGetProperty("command", out _));

        var mcp = hooks[2];
        Assert.Equal("mcp_notify_alert", mcp.GetProperty("tool").GetString());
        Assert.Equal("{{summary}}", mcp.GetProperty("input").GetProperty("text").GetString());
        Assert.False(mcp.TryGetProperty("timeoutMs", out _)); // ต่ำกว่า 100 = ตัดทิ้ง (core ไม่รับ)

        var empty = hooks[3];
        Assert.False(empty.TryGetProperty("command", out _)); // ช่องว่างไม่ถูกส่ง
        Assert.False(empty.TryGetProperty("matcher", out _));
        Assert.True(empty.GetProperty("enabled").GetBoolean());
    }
}
