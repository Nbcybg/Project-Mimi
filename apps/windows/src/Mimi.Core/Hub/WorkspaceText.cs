using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Hub;

/// <summary>
/// The words of an agent's folder and command settings, and of the preview shown before an
/// existing agent moves to a folder of its own (the core's <c>WorkspacePreviewView</c>).
/// A private folder limits Mimi's file tools. It is not a sandbox, and nothing here says it is.
/// </summary>
public static class WorkspaceText
{
    public static string FolderHint =>
        Loc.T("workspace.isolated_mimis_file_tools_can_open");

    public static string WorkingFolderLabel(string needs) => needs switch
    {
        "repo" => Loc.T("workspace.working_folder_this_agents_git_repo"),
        "folder" => Loc.T("workspace.working_folder_the_folder_it_manages"),
        _ => Loc.T("workspace.working_folder_optional_read_and_write"),
    };

    public static string NewAgentHint =>
        Loc.T("workspace.a_new_agent_always_gets_its");

    /// <summary>
    /// A folder picked for an agent's work: why it cannot be granted, else the allowed folders it
    /// needs. The first allowed folder holds every agent's own folder, so it (or anything around
    /// it) is never granted whole. It is added after the others, so the first one stays first.
    /// </summary>
    public static (string? Problem, IReadOnlyList<string> AllowedDirs) FolderForAgent(string picked, IReadOnlyList<string> allowed)
    {
        static string Clean(string path) => path.TrimEnd('/', '\\');
        static bool Inside(string child, string parent) =>
            string.Equals(Clean(child), Clean(parent), StringComparison.OrdinalIgnoreCase)
            || (Clean(child).StartsWith(Clean(parent), StringComparison.OrdinalIgnoreCase) && child.Length > Clean(parent).Length && child[Clean(parent).Length] is '/' or '\\');
        if (allowed.Count > 0 && (Inside(allowed[0], picked) || Inside(picked, allowed[0].TrimEnd('/', '\\') + "\\mimi-workspaces")))
        {
            return (Loc.T("workspace.this_folder_contains_every_agents"), allowed);
        }
        return (null, allowed.Any(dir => Inside(picked, dir)) ? allowed : [.. allowed, picked]);
    }

    /// <summary>The project folders of one access, one per line, as the form shows them.</summary>
    public static string FolderLines(JsonObject agent, string access) => agent["folders"] is JsonArray folders
        ? string.Join("\n", folders.OfType<JsonObject>().Where(grant => (grant.Str("access") == "write" ? "write" : "read") == access).Select(grant => grant.Str("path")))
        : "";

    /// <summary>The two boxes back as the agent's <c>folders</c>.</summary>
    public static JsonArray Folders(string writeLines, string readLines)
    {
        IEnumerable<JsonNode?> Grants(string lines, string access) => lines.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => (JsonNode?)new JsonObject { ["path"] = path, ["access"] = access });
        return new JsonArray([.. Grants(writeLines, "write"), .. Grants(readLines, "read")]);
    }

    /// <summary>The tools the server says are off for this agent; empty when none (or an older server).</summary>
    public static string OffTools(JsonObject agent) => agent["offTools"] is JsonArray { Count: > 0 } off
        ? Loc.T("workspace.listed_tools_that_are_off_right") + string.Join(", ", off.OfType<JsonObject>().Select(tool => tool.Str("name")))
        : "";

    public static IReadOnlyList<(string Value, string Label)> ShellChoices =>
    [
        ("default", Loc.T("workspace.default_off_when_the_folder_is")),
        ("off", Loc.T("workspace.off_no_tools_that_run_commands")),
        ("ask", Loc.T("workspace.ask_every_time_earlier_grants_do")),
        ("normal", Loc.T("workspace.the_agents_normal_permissions")),
    ];

    /// <summary>What to warn about for this choice; empty when there is nothing to warn about.</summary>
    public static string ShellWarning(bool privateFolder, string shell) => privateFolder && shell is "ask" or "normal"
        ? Loc.T("workspace.the_folder_does_not_confine_the")
        : "";

    /// <summary>The preview as lines to read, in the order they matter.</summary>
    public static IReadOnlyList<(string Heading, IReadOnlyList<string> Lines)> Sections(JsonElement preview)
    {
        var sections = new List<(string, IReadOnlyList<string>)>();
        void Add(string heading, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count > 0) sections.Add((heading, list));
        }
        Add(Loc.T("workspace.cannot_move_right_now"), preview.Strings("blockers"));
        Add(Loc.T("workspace.working_folder_relative_paths_point_to"),
        [
            Loc.T("workspace.now", ("workingFolderNow", preview.S("workingFolderNow"))),
            Loc.T("workspace.after_the_move", ("workingFolderAfter", preview.S("workingFolderAfter"))),
            Loc.T("workspace.shared_folder", ("sharedFolder", preview.S("sharedFolder"))),
            preview.B("onPc") ? Loc.T("workspace.the_files_are_on_the_connected") : "",
        ]);
        sections[^1] = (sections[^1].Item1, sections[^1].Item2.Where(line => line.Length > 0).ToList());
        Add(Loc.T("workspace.file_tools_will_no_longer_reach"), preview.Strings("lostFolders"));
        Add(Loc.T("workspace.tools_that_will_stop_working"), preview.A("lostTools").Select(tool => $"{tool.S("name")} — {tool.S("reason")}"));
        Add(Loc.T("workspace.paths_in_this_agents_workflows"), preview.A("workflows").Select(entry => $"{entry.S("workflow")} › {entry.S("node")}: {entry.S("path")} — {Effect(entry.S("effect"))}"));
        Add(Loc.T("workspace.paths_used_before_that_will_be"), preview.Strings("outside"));
        return sections;
    }

    private static string Effect(string effect) => effect switch
    {
        "moves" => Loc.T("workspace.will_point_to_the_new_folder"),
        "works" => Loc.T("workspace.still_works_inside_an_added_folder"),
        "breaks" => Loc.T("workspace.will_stop_working"),
        _ => Loc.T("workspace.built_at_run_time_check_it"),
    };

    public static IReadOnlyList<string> Files(JsonElement preview) => preview.Strings("files").ToList();

    public static bool CanApply(JsonElement preview) => !preview.B("alreadyPrivate") && !preview.Strings("blockers").Any();

    public static string Result(JsonElement result)
    {
        var failed = result.A("failed").Select(entry => $"{entry.S("path")}: {entry.S("error")}").ToList();
        if (!result.B("switched")) return Loc.T("workspace.not_moved_yet_file_s_could", ("count", failed.Count), ("list", string.Join("\n", failed)));
        var kept = result.Strings("kept").Count();
        return Loc.T("workspace.moved_copied_file_s_the_originals", ("count", result.Strings("copied").Count()), ("kept", (kept > 0 ? Loc.T("workspace.file_s_already_existed_not_overwritten", ("kept", kept)) : "")));
    }

    public static string PreviewFrame(string agent, string shell, bool sharedRead, JsonArray folders) => Frame("workspace-preview", agent, shell, sharedRead, folders, null);

    public static string MigrateFrame(string agent, string shell, bool sharedRead, JsonArray folders, IEnumerable<string> copy) => Frame("workspace-migrate", agent, shell, sharedRead, folders, copy);

    private static string Frame(string type, string agent, string shell, bool sharedRead, JsonArray folders, IEnumerable<string>? copy)
    {
        var frame = new JsonObject { ["type"] = type, ["name"] = agent };
        // "default" means: let the server work out what the agent would have.
        if (shell is "off" or "ask" or "normal") frame["shell"] = shell;
        frame["sharedFolderRead"] = sharedRead;
        frame["folders"] = folders.DeepClone();
        if (copy is not null) frame["copy"] = new JsonArray(copy.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
        return frame.ToJsonString();
    }
}
