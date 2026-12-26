using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Chat;

/// <summary>The kind of one value in a JSON outline.</summary>
public enum JsonKind
{
    Object,
    Array,
    String,
    Number,
    Bool,
    Null,
}

/// <summary>
/// One value of a JSON document, ready to draw as a tree. It holds no UI types: the parsing and the
/// formatting are here so they can be tested without a window, and Mimi.App's JsonView draws them.
/// </summary>
/// <param name="Path">Where it sits in the tree ("0", then "0.1"): the view keeps what is folded by it.</param>
/// <param name="Key">The property name in its parent object; empty at the root and for array items.</param>
/// <param name="Text">A leaf's text: a string's own characters, or the literal as JSON writes it.</param>
/// <param name="Children">The fields of an object, or the items of an array.</param>
public sealed record JsonOutlineNode(string Path, JsonKind Kind, string Key, string Text, IReadOnlyList<JsonOutlineNode> Children)
{
    /// <summary>An object or an array: it has a chevron and opens.</summary>
    public bool Folds => Kind is JsonKind.Object or JsonKind.Array;

    /// <summary>A string too long to draw whole: the view cuts it to a few lines and can open it in full.</summary>
    public bool IsLongString => Kind == JsonKind.String && Text.Length > JsonOutline.LongString;

    /// <summary>The key as a line writes it ("name: "), empty for the root and for array items.</summary>
    public string Label => Key.Length == 0 ? "" : $"{Key}: ";

    /// <summary>What a container says beside its name: "{3}" for three fields, "[12]" for twelve items;
    /// an empty one is drawn as it is written ("{}", "[]"), not as a count of nothing.</summary>
    public string Shape => Kind switch
    {
        JsonKind.Object => Children.Count == 0 ? "{}" : $"{{{Children.Count}}}",
        JsonKind.Array => Children.Count == 0 ? "[]" : $"[{Children.Count}]",
        _ => "",
    };
}

/// <summary>One line of the drawn tree: how deep it is, what it is, and the text drawn for it.</summary>
/// <param name="Cut">The text was longer than what was left of the cap: it stops at "…".</param>
public sealed record JsonOutlineRow(int Depth, JsonOutlineNode Node, string Text, bool Cut);

/// <summary>
/// A tool row's input or output read as JSON: the tree when it is an object or an array (also one held
/// inside a JSON string), else the text itself. A very long part stops at <see cref="Limit"/> characters.
/// </summary>
/// <param name="Root">The tree to draw; null when the text is not an object or an array.</param>
/// <param name="Raw">The text as it came.</param>
public sealed record JsonOutline(JsonOutlineNode? Root, string Raw)
{
    /// <summary>How much of one part is drawn before the "show all" link (the tool row's old cap).</summary>
    public const int Limit = 8000;

    /// <summary>A string longer than this is drawn cut to a few lines, with a link to open it in full.</summary>
    public const int LongString = 400;

    /// <summary>The first two levels (the root and its children) start open.</summary>
    public const int OpenLevels = 2;

    /// <summary>How deep a JSON string inside a JSON string inside … is followed.</summary>
    private const int MaxDepth = 8;

    public bool IsJson => Root is not null;

    public bool IsEmpty => Raw.Trim().Length == 0;

    /// <summary>The levels that start open: the root (0) and its children (1).</summary>
    public static bool OpenByDefault(int depth) => depth < OpenLevels;

    /// <summary>
    /// Reads a part's text: an object or an array at its root (also when the whole text is a JSON
    /// string holding one) becomes a tree; anything else stays text.
    /// </summary>
    public static JsonOutline Parse(string? raw)
    {
        var text = raw ?? "";
        return new JsonOutline(Read(text.Trim(), 0), text);
    }

    private static JsonOutlineNode? Read(string text, int depth)
    {
        if (text.Length == 0 || depth > MaxDepth) return null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
        // A string that holds JSON ("{\"a\":1}"): the tree is of what it holds.
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String)
        {
            var inside = value.GetValue<string>().Trim();
            return inside.Length > 0 && inside[0] is '{' or '[' ? Read(inside, depth + 1) : null;
        }
        return node is JsonObject or JsonArray ? FromNode(node, "0", "") : null;
    }

    private static JsonOutlineNode FromNode(JsonNode? node, string path, string key)
    {
        switch (node)
        {
            case JsonObject obj:
                return new JsonOutlineNode(path, JsonKind.Object, key, "",
                    obj.Select((entry, index) => FromNode(entry.Value, $"{path}.{index}", entry.Key)).ToList());
            case JsonArray array:
                return new JsonOutlineNode(path, JsonKind.Array, key, "",
                    array.Select((item, index) => FromNode(item, $"{path}.{index}", "")).ToList());
            case JsonValue value:
                return value.GetValueKind() switch
                {
                    JsonValueKind.String => new JsonOutlineNode(path, JsonKind.String, key, value.GetValue<string>(), []),
                    JsonValueKind.True => new JsonOutlineNode(path, JsonKind.Bool, key, "true", []),
                    JsonValueKind.False => new JsonOutlineNode(path, JsonKind.Bool, key, "false", []),
                    JsonValueKind.Null => new JsonOutlineNode(path, JsonKind.Null, key, "null", []),
                    _ => new JsonOutlineNode(path, JsonKind.Number, key, value.ToJsonString(), []),
                };
            default:
                return new JsonOutlineNode(path, JsonKind.Null, key, "null", []);
        }
    }

    /// <summary>The text cut to <paramref name="limit"/> characters, and whether it was.</summary>
    public static (string Text, bool Cut) Cut(string text, int limit = Limit) =>
        limit < 0 || text.Length <= limit ? (text, false) : ($"{text[..limit]}…", true);

    /// <summary>
    /// The rows of the tree as drawn: a node, then its children while it is open, depth first.
    /// Stops once the drawn text reaches <paramref name="limit"/> characters, so a very long part
    /// cannot make a huge visual; the last row may be cut short, and <c>Cut</c> says to offer "show all".
    /// </summary>
    /// <param name="open">Whether to draw a node's children: the view decides by depth and by its folds.</param>
    public static (IReadOnlyList<JsonOutlineRow> Rows, bool Cut) Rows(JsonOutlineNode root, Func<JsonOutlineNode, int, bool> open, int limit = Limit)
    {
        var rows = new List<JsonOutlineRow>();
        long used = 0;
        var cut = false;
        void Walk(JsonOutlineNode node, int depth)
        {
            if (cut) return;
            var fixedPart = node.Label.Length + node.Shape.Length + 1;
            var text = node.Folds ? "" : node.Text;
            if (used + fixedPart + text.Length > limit)
            {
                // Draw what still fits of a leaf, so the cap cuts the text and not a whole line.
                var left = (int)Math.Max(0, limit - used - fixedPart);
                if (left > 0 && !node.Folds)
                {
                    rows.Add(new JsonOutlineRow(depth, node, text[..Math.Min(left, text.Length)], true));
                    used = limit;
                }
                cut = true;
                return;
            }
            used += fixedPart + text.Length;
            rows.Add(new JsonOutlineRow(depth, node, text, false));
            if (!node.Folds || !open(node, depth)) return;
            foreach (var child in node.Children) Walk(child, depth + 1);
        }
        Walk(root, 0);
        return (rows, cut);
    }
}
