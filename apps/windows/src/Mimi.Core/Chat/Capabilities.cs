using System.Text.Json;
using System.Text.RegularExpressions;
using Mimi.Core.Hub;

namespace Mimi.Core.Chat;

/// <summary>Where one skill, server or tool stands for the conversation on screen. In the order the list shows them.</summary>
public enum CapabilityState
{
    /// <summary>Called at least once in this session.</summary>
    Used,
    /// <summary>The session may call it.</summary>
    On,
    /// <summary>Switched off (by the user for this session, or the server itself is off).</summary>
    Off,
    /// <summary>Installed, but not given to this agent.</summary>
    Available,
}

public enum CapabilityKind { Skill, Mcp, Connector, Tool }

public sealed record Capability(CapabilityKind Kind, string Name, string Description, CapabilityState State);

/// <summary>One call a turn made: the tool's name and its input as it is shown.</summary>
public sealed record ToolCallSeen(string Name, string Arg);

/// <summary>Sorts out which skills, MCP servers, connectors and tools a session has, has on, and has used.</summary>
public static partial class Capabilities
{
    /// <summary>The tools that open a skill; the skill's name is in their input.</summary>
    private static readonly HashSet<string> SkillTools = new(StringComparer.Ordinal) { "use_skill", "load_skill" };

    // Live, a call shows its input ({"name":"x"}); stored, its summary ("Use skill x").
    [GeneratedRegex(@"""name""\s*:\s*""([^""]+)""|\b(?:Use|Load) skill ([^\s""]+)")]
    private static partial Regex NameInInput();

    public static IReadOnlyCollection<string> SkillsUsed(IEnumerable<ToolCallSeen> calls) =>
        calls.Where(call => SkillTools.Contains(call.Name))
            .Select(call => NameInInput().Match(call.Arg) is { Success: true } match ? match.Groups[1].Value + match.Groups[2].Value : call.Arg.Trim())
            .Where(name => name.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="skills">Every installed skill (the hub's entries).</param>
    /// <param name="servers">Every MCP server (the hub's entries).</param>
    /// <param name="agentSkills">The skills of the agents here; null = the session may use every skill (a coding session).</param>
    /// <param name="agentTools">The tools of the agents here; null = the session may use every server (a coding session).</param>
    /// <param name="off">"skill:name" / "mcp:name" the user switched off.</param>
    /// <param name="connectors">The hub's connectors; only those connected, given to an agent or used are listed.</param>
    /// <param name="connections">The accounts connected to them.</param>
    public static IReadOnlyList<Capability> Of(
        IEnumerable<JsonElement> skills,
        IEnumerable<JsonElement> servers,
        IReadOnlyCollection<string>? agentSkills,
        IReadOnlyCollection<string>? agentTools,
        IEnumerable<ToolCallSeen> calls,
        IReadOnlyCollection<string>? off = null,
        IEnumerable<JsonElement>? connectors = null,
        IEnumerable<JsonElement>? connections = null)
    {
        var seen = calls.ToList();
        var usedSkills = SkillsUsed(seen);
        bool IsOff(string key) => off?.Contains(key, StringComparer.OrdinalIgnoreCase) == true;
        var found = new List<Capability>();

        foreach (var skill in skills)
        {
            var name = skill.S("name");
            if (name.Length == 0) continue;
            var state = usedSkills.Contains(name) ? CapabilityState.Used
                : IsOff($"skill:{name}") ? CapabilityState.Off
                : agentSkills is null || agentSkills.Contains(name, StringComparer.OrdinalIgnoreCase) ? CapabilityState.On
                : CapabilityState.Available;
            found.Add(new Capability(CapabilityKind.Skill, name, skill.S("description"), state));
        }

        var serverNames = new List<string>();
        foreach (var server in servers)
        {
            var name = server.S("name");
            if (name.Length == 0) continue;
            serverNames.Add(name);
            var prefix = $"mcp_{name}";
            bool FromIt(string tool) => tool == prefix || tool.StartsWith(prefix + "_", StringComparison.Ordinal);
            var state = seen.Any(call => FromIt(call.Name)) ? CapabilityState.Used
                : !server.B("enabled") || IsOff($"mcp:{name}") ? CapabilityState.Off
                : agentTools is null || agentTools.Any(FromIt) ? CapabilityState.On
                : CapabilityState.Available;
            var title = server.S("title") is { Length: > 0 } shown ? shown : "";
            found.Add(new Capability(CapabilityKind.Mcp, name, server.S("error") is { Length: > 0 } error ? error : title, state));
        }

        // A connector's tools are "<key>_<operation>"; it works only with a connected account.
        var connected = (connections ?? []).Where(connection => connection.B("connected"))
            .Select(connection => connection.S("connector")).ToHashSet(StringComparer.Ordinal);
        var connectorTools = new HashSet<string>(StringComparer.Ordinal);
        foreach (var connector in connectors ?? [])
        {
            var key = connector.S("key");
            if (key.Length == 0) continue;
            var tools = connector.A("operations").Select(operation => $"{key}_{operation.S("key")}").ToHashSet(StringComparer.Ordinal);
            connectorTools.UnionWith(tools);
            var used = seen.Any(call => tools.Contains(call.Name));
            var given = agentTools?.Any(tools.Contains) == true;
            var linked = connected.Contains(key);
            if (!used && !given && !linked) continue;
            var state = used ? CapabilityState.Used
                : given && linked ? CapabilityState.On
                : given ? CapabilityState.Off
                : CapabilityState.Available;
            var label = connector.S("label") is { Length: > 0 } shown ? shown : key;
            found.Add(new Capability(CapabilityKind.Connector, label, connector.S("description"), state));
        }

        // The agent's other tools: what it was given, and anything else a call showed it has.
        var usedTools = seen.Select(call => call.Name).Where(name => !SkillTools.Contains(name)).ToHashSet(StringComparer.Ordinal);
        foreach (var name in (agentTools ?? []).Concat(usedTools).Distinct(StringComparer.Ordinal))
        {
            if (connectorTools.Contains(name)) continue;
            if (serverNames.Any(server => name == $"mcp_{server}" || name.StartsWith($"mcp_{server}_", StringComparison.Ordinal))) continue;
            found.Add(new Capability(CapabilityKind.Tool, name, "", usedTools.Contains(name) ? CapabilityState.Used : CapabilityState.On));
        }

        return found.OrderBy(item => item.Kind).ThenBy(item => item.State).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
