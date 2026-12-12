using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mimi.Core.Protocol;

namespace Mimi.Core.Hub;

/// <summary>
/// SKILL.md files in and out of the skill hub: a draft parsed from a file the person picks
/// (Mimi's format or Claude's — <c>allowed-tools</c> is taken as the tool list), and the file
/// built back from a skill for sharing. The same rules as the web client's import/export.
/// </summary>
public static partial class Skills
{
    [GeneratedRegex(@"^\uFEFF?---\r?\n([\s\S]*?)\r?\n---[ \t]*\r?\n?([\s\S]*)$")]
    private static partial Regex FrontmatterFormat();

    /// <summary>Reads one SKILL.md into a hub draft (name, description, model, tools, body); null when the file has no skill in it.</summary>
    public static JsonObject? ParseMarkdown(string text, string fileName)
    {
        var match = FrontmatterFormat().Match(text);
        var meta = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var body = text;
        if (match.Success)
        {
            body = match.Groups[2].Value;
            string? listKey = null;
            foreach (var raw in match.Groups[1].Value.Split(["\r\n", "\n"], StringSplitOptions.None))
            {
                if (Regex.Match(raw, @"^\s+-\s+(.*)$") is { Success: true } item && listKey is not null)
                {
                    ((List<string>)meta[listKey]!).Add(Unquote(item.Groups[1].Value));
                    continue;
                }
                var pair = Regex.Match(raw, @"^([A-Za-z][\w-]*)\s*:\s*(.*)$");
                if (!pair.Success) continue;
                var key = pair.Groups[1].Value.ToLowerInvariant();
                var value = pair.Groups[2].Value.Trim();
                if (value.Length == 0)
                {
                    meta[key] = new List<string>();
                    listKey = key;
                }
                else
                {
                    listKey = null;
                    meta[key] = value.StartsWith('[')
                        ? value.Trim('[', ']').Split(',').Select(part => Unquote(part.Trim())).Where(part => part.Length > 0).ToList()
                        : Unquote(value);
                }
            }
        }
        var fromFile = Regex.Replace(Path.GetFileNameWithoutExtension(fileName ?? ""), @"^(SKILL)$", "", RegexOptions.IgnoreCase).Trim();
        var name = CleanName(meta.TryGetValue("name", out var named) ? named?.ToString() ?? "" : fromFile.Length > 0 ? fromFile : "");
        var toolsRaw = meta.TryGetValue("tools", out var listed) ? listed : meta.TryGetValue("allowed-tools", out var allowed) ? allowed : new List<string>();
        var tools = toolsRaw switch
        {
            string words => Regex.Split(words, @"[,\s]+").Where(word => word.Length > 0).ToList(),
            IEnumerable<string> list => list.Where(tool => tool.Length > 0).ToList(),
            _ => new List<string>(),
        };
        var firstLine = body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#'), "");
        var description = meta.TryGetValue("description", out var described) ? described?.ToString() ?? "" : firstLine;
        if (name.Length == 0 || description.Trim().Length == 0) return null;
        return J.O(
            ("name", name),
            ("description", description.Length > 300 ? description[..300] : description),
            ("model", meta.TryGetValue("model", out var model) && model is string own ? own : ""),
            ("tools", new JsonArray(tools.Select(tool => (JsonNode)tool).ToArray())),
            ("body", body.Trim()));
    }

    /// <summary>A skill name takes lowercase letters, digits and "-" only; anything else becomes one.</summary>
    public static string CleanName(string raw) =>
        Regex.Replace(Regex.Replace(raw.Trim().ToLowerInvariant(), @"[^a-z0-9-]+", "-"), @"^-+|-+$", "").Trim('-');

    /// <summary>Strips quotes the way YAML writes them: "…" is JSON, '…' has '' for a literal '.</summary>
    private static string Unquote(string value)
    {
        var text = value.Trim();
        if (text.Length >= 2 && text.StartsWith('"') && text.EndsWith('"'))
        {
            try
            {
                return JsonSerializer.Deserialize<string>(text, MimiJson.Options) ?? text[1..^1];
            }
            catch (JsonException)
            {
                return text[1..^1];
            }
        }
        return text.Length >= 2 && text.StartsWith('\'') && text.EndsWith('\'') ? text[1..^1].Replace("''", "'") : text;
    }

    /// <summary>A skill as a SKILL.md file: YAML frontmatter (the model and tools when it has them), then the instructions.</summary>
    public static string BuildMarkdown(JsonElement skill)
    {
        var yaml = new List<string> { $"name: {skill.S("name")}", $"description: {JsonSerializer.Serialize(skill.S("description"), MimiJson.Options)}" };
        if (skill.S("model") is { Length: > 0 } model) yaml.Add($"model: {model}");
        var tools = skill.A("tools").Select(tool => tool.ToString() ?? "").Where(tool => tool.Length > 0).ToList();
        if (tools.Count > 0) yaml.Add("tools:" + string.Concat(tools.Select(tool => $"\n  - {tool}")));
        return $"---\n{string.Join("\n", yaml)}\n---\n{skill.S("body").Trim()}\n";
    }

    /// <summary>Every user skill of the hub as one file (the web client's export): <c>{ kind: "mimi-skills", version: 1, items: […] }</c>.</summary>
    public static string BuildExportJson(IEnumerable<JsonElement> skills)
    {
        var items = new JsonArray();
        foreach (var skill in skills)
        {
            if (skill.B("builtin")) continue;
            var item = skill.Obj().Without("builtin", "files");
            items.Add(item);
        }
        return new JsonObject { ["kind"] = "mimi-skills", ["version"] = 1, ["items"] = items }.ToJsonString(MimiJson.Options);
    }

    /// <summary>The skills in a file exported above — items with a name and instructions.</summary>
    public static IEnumerable<JsonObject> ParseJson(string text)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            yield break;
        }
        if (root?["items"] is not JsonArray items) yield break;
        foreach (var item in items)
        {
            if (item is not JsonObject skill || skill.Str("name").Length == 0 || skill.Str("body").Trim().Length == 0) continue;
            yield return new JsonObject
            {
                ["name"] = CleanName(skill.Str("name")),
                ["description"] = skill.Str("description"),
                ["model"] = skill.Str("model"),
                ["tools"] = (skill["tools"] as JsonArray)?.DeepClone() ?? new JsonArray(),
                ["body"] = skill.Str("body").Trim(),
            };
        }
    }
}
