using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Hub;

/// <summary>
/// Making an agent from a starter (protocol.ts AgentPresetView), the same way on every screen.
/// A starter with <c>requiresFolder</c> works on files the user names: the folder is chosen when
/// the agent is made, and neither an empty folder nor all allowed folders stands in for it.
/// </summary>
public static class PresetAgents
{
    /// <summary>"repo", "folder", or "" for a starter that needs neither.</summary>
    public static string Needs(JsonElement preset) => preset.S("requiresFolder");

    public static string FolderLabel => Loc.T("manage.folder_to_work_in_full_path");

    /// <summary>The agent of an <c>agent-save</c> frame copied from a starter.</summary>
    public static JsonObject View(JsonElement preset, string name, string displayName, string model = "", string workingFolder = "")
    {
        var agent = J.O(
            ("name", JsonValue.Create(name)),
            ("displayName", JsonValue.Create(displayName)),
            ("description", JsonValue.Create(preset.S("description"))),
            ("systemPrompt", JsonValue.Create(preset.S("systemPrompt"))),
            ("models", model.Length > 0 ? J.O(("model", JsonValue.Create(model))) : new JsonObject()),
            ("tools", new JsonArray(preset.Strings("tools").Select(tool => (JsonNode?)JsonValue.Create(tool)).ToArray())),
            ("canMessage", new JsonArray()),
            ("budgets", J.O(("maxRounds", 12), ("maxTokens", 200000))));
        if (Needs(preset) is { Length: > 0 } needs)
        {
            // Sent even when empty, so the server says what is missing.
            agent["requiresFolder"] = needs;
            agent["workingFolder"] = workingFolder.Trim();
        }
        return agent;
    }

    /// <summary>
    /// The agent that already does the work of a starter that needs a folder: the one with the
    /// starter's name, else one made for the same kind of folder and given one. null = the user
    /// has to make it and choose the folder.
    /// </summary>
    public static string? ForFolderWork(JsonElement preset, IEnumerable<JsonElement> agents)
    {
        var known = agents.ToList();
        var named = known.FirstOrDefault(agent => agent.S("name") == preset.S("name") && (agent.S("requiresFolder").Length == 0 || agent.S("workingFolder").Length > 0));
        if (named.ValueKind == JsonValueKind.Object) return named.S("name");
        var same = known.FirstOrDefault(agent => agent.S("requiresFolder") == Needs(preset) && agent.S("workingFolder").Length > 0);
        return same.ValueKind == JsonValueKind.Object ? same.S("name") : null;
    }
}
