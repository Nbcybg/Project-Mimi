using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;

namespace Mimi.Core.Tests;

/// <summary>The chat channels page: what it asks the server for.</summary>
public class ChannelTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static EntityAction Action(string label) => Catalog.Channels.Actions!.Single(action => action.Label.StartsWith(label, StringComparison.Ordinal));

    [Fact]
    public void The_hub_has_a_channels_tab_and_each_row_says_its_state()
    {
        Assert.Contains(Catalog.HubTabs, tab => tab.Key == "channels");
        var row = Element("""{"id":3,"kind":"slack","chatTitle":"มิมิ","state":"linked","externalLabel":"U1"}""");
        Assert.Equal("Slack → มิมิ", Catalog.Channels.Title(row));
        Assert.Equal("● เชื่อมแล้ว · U1", Catalog.Channels.Subtitle!(row));
        Assert.Equal("""{"type":"channel-delete","id":3}""", Catalog.Channels.Delete!(row));
        Assert.True(Action("ปิดช่อง").When!(row));
        Assert.False(Action("เปิดช่อง").When!(row));
        Assert.Equal("""{"type":"channel-code","id":3}""", Action("สร้างโค้ดใหม่").Frame(row, [])!);
    }

    [Fact]
    public void Connecting_sends_the_agent_and_secret_names_never_a_token()
    {
        var frame = Element(Action("เชื่อม Slack").Frame(default, new JsonObject { ["agent"] = "mimi", ["tokenSecret"] = "", ["appSecret"] = "MY_APP" })!);
        Assert.Equal(("channel-create", "slack", "mimi", "", "MY_APP"),
            (frame.GetProperty("type").GetString(), frame.GetProperty("kind").GetString(), frame.GetProperty("agent").GetString(), frame.GetProperty("tokenSecret").GetString(), frame.GetProperty("appSecret").GetString()));
    }
}
