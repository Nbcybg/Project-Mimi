using System.Text.Json.Nodes;

namespace Mimi.Core.Hub;

/// <summary>
/// Whether a form holds something that would be lost: what it edits now against what it started from. A flag
/// raised by "a control changed" cannot tell: WinUI's boxes write their own first value back after they are drawn
/// (and turn line ends into <c>\r</c>), which would ask about changes nobody made. So the values are compared, and
/// what says nothing — a missing field, <c>""</c>, an empty list or object, the kind of line end — is the same.
/// </summary>
public static class FormChanges
{
    /// <param name="saved">Top-level fields the screen stores by itself at once (an agent's pictures): never unsaved.</param>
    public static string Snapshot(JsonObject item, params string[] saved)
    {
        var copy = (JsonObject)item.DeepClone();
        foreach (var key in saved) copy.Remove(key);
        return Normal(copy)?.ToJsonString() ?? "{}";
    }

    public static bool Changed(string snapshot, JsonObject now, params string[] saved) =>
        !JsonNode.DeepEquals(JsonNode.Parse(snapshot), JsonNode.Parse(Snapshot(now, saved)));

    private static JsonNode? Normal(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject json:
                var kept = new JsonObject();
                foreach (var (key, value) in json)
                {
                    if (Normal(value) is { } normal) kept[key] = normal;
                }
                return kept.Count > 0 ? kept : null;
            case JsonArray array:
                // An entry keeps its place even when it says nothing: a list of two empty rows is not a list of one.
                return array.Count > 0 ? new JsonArray(array.Select(entry => Normal(entry) ?? JsonValue.Create("")).ToArray()) : null;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return text.Length > 0 ? JsonValue.Create(text.Replace("\r\n", "\n").Replace('\r', '\n')) : null;
            default:
                return node?.DeepClone();
        }
    }
}
