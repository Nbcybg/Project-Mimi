using System.Text.Json.Nodes;

namespace Mimi.Core.Desktop;

/// <summary>Which side zone of the Workspace window, left or right of the chat (the start/end side of the layout).</summary>
public enum WorkspaceSide
{
    Left,
    Right,
}

/// <summary>The tabs of the Workspace dock (right zone). Ids are what config.json keeps.</summary>
public static class DockTabs
{
    public const string Changes = "changes";
    public const string Browser = "browser";
    public const string Files = "files";
    public const string Terminal = "terminal";
    public const string Tasks = "tasks";
    public const string Plan = "plan";
    public const string Activity = "activity";
    public const string Usage = "usage";
    public const string History = "history";

    /// <summary>In the order the tab strip shows them.</summary>
    public static readonly IReadOnlyList<string> All = [Changes, Browser, Files, Terminal, Tasks, Plan, Activity, Usage, History];

    /// <summary>People who knew the old Workspace find the file tree first.</summary>
    public const string Default = Files;

    /// <summary>The tabs open on a first start, in strip order; the others are opened from the "+" button.</summary>
    public static readonly IReadOnlyList<string> DefaultOpen = [Browser, Files, Terminal];

    public static string Normalize(string? id) => id is not null && All.Contains(id) ? id : Default;
}

/// <summary>
/// What the Workspace window remembers of its three zones (sessions | chat | dock): which side zones are open,
/// how wide they are as a fraction of the window (not pixels, so another screen keeps the proportions), and the
/// dock's tab. A null ratio is "the default width". The chat in the middle cannot be closed, so it has no state.
/// </summary>
public sealed class WorkspaceLayoutState
{
    public bool LeftVisible { get; set; } = true;
    public bool RightVisible { get; set; } = true;
    public double? LeftRatio { get; set; }
    public double? RightRatio { get; set; }
    public string DockTab { get; set; } = DockTabs.Default;

    /// <summary>The tabs showing in the dock's strip, in order. The chosen tab is always one of them, and there is always at least one.</summary>
    public List<string> OpenTabs { get; set; } = [.. DockTabs.DefaultOpen];

    /// <summary>The chat's mode (see <see cref="ChatModes"/>), the model it talks to ("" = the core's default), and its effort (see <see cref="ChatEfforts"/>).</summary>
    public string ChatMode { get; set; } = ChatModes.Default;
    public string ChatModel { get; set; } = "";
    public string ChatEffort { get; set; } = ChatEfforts.Default;

    /// <summary>The models picked lately (newest first) and the folders opened lately (newest first), for the pickers' "recent" parts.</summary>
    public List<string> RecentModels { get; set; } = [];
    public List<string> RecentFolders { get; set; } = [];

    /// <summary>The models the person starred (★) in a model picker, by ref. Client-local to this
    /// machine (like <see cref="RecentModels"/>); deliberately separate from the coding favourites.</summary>
    public List<string> FavoriteModels { get; set; } = [];

    /// <summary>Reasoning effort chosen per model ref in a picker ("" = the model's default, not stored).</summary>
    public Dictionary<string, string> ModelEfforts { get; set; } = [];

    /// <summary>The added folders a new session of each project folder starts with, by <see cref="CodeSessionRows.FolderKey"/> in lower case.</summary>
    public Dictionary<string, List<string>> ExtraFolders { get; set; } = [];

    public IReadOnlyList<string> ExtraFoldersOf(string folder) =>
        ExtraFolders.TryGetValue(CodeSessionRows.FolderKey(folder).ToLowerInvariant(), out var extra) ? extra : [];

    public void SetExtraFoldersOf(string folder, IReadOnlyList<string> extra)
    {
        var key = CodeSessionRows.FolderKey(folder).ToLowerInvariant();
        if (extra.Count == 0) ExtraFolders.Remove(key);
        else ExtraFolders[key] = [.. extra];
    }

    /// <summary>How the session list is grouped and which quick choice it shows (see <see cref="SessionChoices"/>); kept so it opens as it was left.</summary>
    public string SessionGrouping { get; set; } = "folder";
    public string SessionQuick { get; set; } = "all";

    /// <summary>The headings of the session list the user folded (see <see cref="CodeSessionRow.Key"/>).</summary>
    public List<string> CollapsedGroups { get; set; } = [];

    /// <summary>The chat shows only what was said (no command lines), and how replies should be written (see <see cref="ChatStyles"/>).</summary>
    public bool TranscriptOnly { get; set; }
    public string OutputStyle { get; set; } = ChatStyles.Default;

    /// <summary>The MCP servers and skills the person switched off in the chat's extensions menu, as <see cref="ExtensionChoice"/> keys. Everything else is on.</summary>
    public List<string> OffExtensions { get; set; } = [];

    /// <summary>
    /// Keeps a session's model, effort and mode as what the next new session starts with. Bypass is never carried on:
    /// each session gets it only by the person's own yes.
    /// </summary>
    public void Remember(Protocol.CodeSessionView session)
    {
        ChatModel = session.Model;
        ChatEffort = CodingSettings.Efforts.Contains(session.Effort) ? session.Effort : ChatEfforts.Default;
        ChatMode = session.Mode == ChatModes.Bypass ? ChatModes.Build : ChatModes.Normalize(session.Mode);
    }

    /// <summary>Chooses a tab, opening it at the end of the strip when it was closed.</summary>
    public void OpenTab(string id)
    {
        id = DockTabs.Normalize(id);
        if (!OpenTabs.Contains(id)) OpenTabs.Add(id);
        DockTab = id;
    }

    /// <summary>
    /// Takes a tab out of the strip (nothing it holds is lost: the dock only stops showing it). The last tab stays.
    /// When the chosen tab closes, its neighbour is chosen: the next one, else the one before.
    /// </summary>
    public bool CloseTab(string id)
    {
        var at = OpenTabs.IndexOf(id);
        if (at < 0 || OpenTabs.Count <= 1) return false;
        OpenTabs.RemoveAt(at);
        if (DockTab == id) DockTab = OpenTabs[Math.Min(at, OpenTabs.Count - 1)];
        return true;
    }

    public bool Visible(WorkspaceSide side) => side == WorkspaceSide.Left ? LeftVisible : RightVisible;

    public double? Ratio(WorkspaceSide side) => side == WorkspaceSide.Left ? LeftRatio : RightRatio;

    public WorkspaceLayoutState Clone() => new()
    {
        LeftVisible = LeftVisible,
        RightVisible = RightVisible,
        LeftRatio = LeftRatio,
        RightRatio = RightRatio,
        DockTab = DockTab,
        OpenTabs = [.. OpenTabs],
        ChatMode = ChatMode,
        ChatModel = ChatModel,
        ChatEffort = ChatEffort,
        SessionGrouping = SessionGrouping,
        SessionQuick = SessionQuick,
        CollapsedGroups = [.. CollapsedGroups],
        TranscriptOnly = TranscriptOnly,
        OutputStyle = OutputStyle,
        RecentModels = [.. RecentModels],
        FavoriteModels = [.. FavoriteModels],
        ModelEfforts = new Dictionary<string, string>(ModelEfforts),
        RecentFolders = [.. RecentFolders],
        ExtraFolders = ExtraFolders.ToDictionary(entry => entry.Key, entry => entry.Value.ToList()),
        OffExtensions = [.. OffExtensions],
    };

    public JsonObject ToJson()
    {
        var efforts = new JsonObject();
        foreach (var (modelRef, effort) in ModelEfforts) efforts[modelRef] = JsonValue.Create(effort);
        var json = new JsonObject
        {
            ["leftVisible"] = LeftVisible,
            ["rightVisible"] = RightVisible,
            ["dockTab"] = DockTab,
            ["dockTabs"] = new JsonArray(OpenTabs.Select(tab => (JsonNode)JsonValue.Create(tab)!).ToArray()),
            ["chatMode"] = ChatMode,
            ["chatModel"] = ChatModel,
            ["chatEffort"] = ChatEffort,
            ["sessionGrouping"] = SessionGrouping,
            ["sessionQuick"] = SessionQuick,
            ["sessionCollapsed"] = new JsonArray(CollapsedGroups.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
            ["transcriptOnly"] = TranscriptOnly,
            ["outputStyle"] = OutputStyle,
            ["recentModels"] = new JsonArray(RecentModels.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
            ["favoriteModels"] = new JsonArray(FavoriteModels.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
            ["modelEfforts"] = efforts,
            ["recentFolders"] = new JsonArray(RecentFolders.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
            ["offExtensions"] = new JsonArray(OffExtensions.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
        };
        if (LeftRatio is { } left) json["leftRatio"] = left;
        if (RightRatio is { } right) json["rightRatio"] = right;
        return json;
    }

    /// <summary>
    /// Reads what <see cref="ToJson"/> wrote. A damaged or hand-edited value never stops the app: each part that
    /// is not usable falls back to its default, and a ratio that is merely too small or too large is clamped.
    /// </summary>
    public static WorkspaceLayoutState FromJson(JsonNode? node)
    {
        var state = new WorkspaceLayoutState();
        if (node is not JsonObject json) return state;
        if (Flag(json["leftVisible"]) is { } left) state.LeftVisible = left;
        if (Flag(json["rightVisible"]) is { } right) state.RightVisible = right;
        state.LeftRatio = Fraction(json["leftRatio"]);
        state.RightRatio = Fraction(json["rightRatio"]);
        state.DockTab = DockTabs.Normalize(json["dockTab"] is JsonValue tab && tab.TryGetValue<string>(out var id) ? id : null);
        // The open tabs: only known ids, no repeats; none usable means the defaults, and the chosen tab is always among them.
        if (json["dockTabs"] is JsonArray listed)
        {
            var open = listed.OfType<JsonValue>().Select(value => value.TryGetValue<string>(out var name) ? name : null)
                .Where(name => name is not null && DockTabs.All.Contains(name)).Select(name => name!).Distinct().ToList();
            if (open.Count > 0) state.OpenTabs = open;
        }
        if (!state.OpenTabs.Contains(state.DockTab))
        {
            // A saved choice that is not in the strip (or no saved strip at all): the default tab opens, or the first of the strip.
            if (json["dockTab"] is null && state.OpenTabs.Count > 0) state.DockTab = state.OpenTabs.Contains(DockTabs.Default) ? DockTabs.Default : state.OpenTabs[0];
            else state.OpenTabs.Add(state.DockTab);
        }
        state.ChatMode = ChatModes.Normalize(Text(json["chatMode"]));
        state.ChatEffort = Text(json["chatEffort"]) is { } effort && CodingSettings.Efforts.Contains(effort) ? effort : ChatEfforts.Default;
        state.SessionGrouping = SessionChoices.Id(SessionChoices.Grouping(Text(json["sessionGrouping"])));
        state.SessionQuick = SessionChoices.Id(SessionChoices.Quick(Text(json["sessionQuick"])));
        state.CollapsedGroups = Strings(json["sessionCollapsed"], 200);
        state.TranscriptOnly = Flag(json["transcriptOnly"]) == true;
        state.OutputStyle = ChatStyles.Normalize(Text(json["outputStyle"]));
        state.ChatModel = Text(json["chatModel"]) is { Length: > 0 and <= 200 } model ? model : "";
        state.RecentModels = Strings(json["recentModels"], RecentList.MaxModels);
        state.FavoriteModels = Strings(json["favoriteModels"], 200);
        if (json["modelEfforts"] is JsonObject storedEfforts)
        {
            foreach (var (modelRef, effortNode) in storedEfforts)
            {
                var stored = Text(effortNode);
                if (modelRef.Length is > 0 and <= 200 && stored is { Length: > 0 } && ChatEfforts.All.Contains(stored) && state.ModelEfforts.Count < 200)
                    state.ModelEfforts[modelRef] = stored;
            }
        }
        state.RecentFolders = Strings(json["recentFolders"], RecentList.MaxFolders);
        state.OffExtensions = Strings(json["offExtensions"], ExtensionChoice.MaxOff);
        // Two wide panes leave the chat nothing: drop the sizes and start from the defaults.
        if ((state.LeftRatio ?? 0) + (state.RightRatio ?? 0) > WorkspaceLayout.MaxCombinedRatio)
        {
            state.LeftRatio = null;
            state.RightRatio = null;
        }
        return state;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static List<string> Strings(JsonNode? node, int max) =>
        node is JsonArray list
            ? list.OfType<JsonValue>().Select(Text).Where(item => item is { Length: > 0 and <= 500 }).Select(item => item!).Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList()
            : [];

    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static double? Fraction(JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue<double>(out var ratio)) return null;
        if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0 || ratio > 1) return null;
        return Math.Clamp(ratio, WorkspaceLayout.MinRatio, WorkspaceLayout.MaxRatio);
    }
}

/// <summary>The widths of the three zones for one window width. Zones that are not shown have width 0.</summary>
/// <param name="LeftShown">The left zone is open and fits.</param>
/// <param name="RightShown">The right zone is open and fits.</param>
/// <param name="Left">Width of the left zone.</param>
/// <param name="Center">Width of the chat zone: what is left over.</param>
/// <param name="Right">Width of the right zone.</param>
/// <param name="LeftSplitter">Width of the splitter next to the left zone (0 when it is not shown).</param>
/// <param name="RightSplitter">Width of the splitter next to the right zone (0 when it is not shown).</param>
/// <param name="LeftSqueezed">The person has it open but the window is too narrow, so it is hidden for now.</param>
/// <param name="RightSqueezed">The same for the right zone.</param>
public readonly record struct ZoneLayout(
    bool LeftShown, bool RightShown,
    double Left, double Center, double Right,
    double LeftSplitter, double RightSplitter,
    bool LeftSqueezed, bool RightSqueezed)
{
    public double Width(WorkspaceSide side) => side == WorkspaceSide.Left ? Left : Right;

    public bool Shown(WorkspaceSide side) => side == WorkspaceSide.Left ? LeftShown : RightShown;
}

/// <summary>
/// The widths of the Workspace window's three zones: pure arithmetic, so it is tested without a window.
/// A narrow window first shrinks the open side zones toward their minimum widths (the chat gets what is left),
/// then hides the side zone opened last; the saved state is never changed by that.
/// </summary>
public static class WorkspaceLayout
{
    public const double DefaultLeft = 260;
    public const double DefaultRight = 420;
    public const double MinLeft = 180;
    public const double MinRight = 320;
    public const double MinCenter = 420;
    /// <summary>Width of a splitter between two zones.</summary>
    public const double Splitter = 5;
    /// <summary>One side zone takes at most this share of the window (and at least <see cref="MinRatio"/>).</summary>
    public const double MaxRatio = 0.6;
    public const double MinRatio = 0.05;
    /// <summary>The saved sizes of both sides together may not pass this share.</summary>
    public const double MaxCombinedRatio = 0.85;
    /// <summary>One press of an arrow key on a splitter.</summary>
    public const double KeyStep = 16;

    public static double Min(WorkspaceSide side) => side == WorkspaceSide.Left ? MinLeft : MinRight;

    public static double Default(WorkspaceSide side) => side == WorkspaceSide.Left ? DefaultLeft : DefaultRight;

    /// <param name="lastOpened">The side the person opened last: the first to give way in a narrow window.</param>
    public static ZoneLayout Compute(WorkspaceLayoutState state, double width, WorkspaceSide lastOpened = WorkspaceSide.Right)
    {
        width = double.IsFinite(width) && width > 0 ? width : 0;
        bool left = state.LeftVisible, right = state.RightVisible;
        double Available() => width - (left ? Splitter : 0) - (right ? Splitter : 0);
        while ((left || right) && (left ? MinLeft : 0) + (right ? MinRight : 0) + MinCenter > Available())
        {
            if (left && right)
            {
                if (lastOpened == WorkspaceSide.Left) left = false;
                else right = false;
            }
            else if (left) left = false;
            else right = false;
        }
        var squeezedLeft = state.LeftVisible && !left;
        var squeezedRight = state.RightVisible && !right;
        if (!left && !right) return new ZoneLayout(false, false, 0, width, 0, 0, 0, squeezedLeft, squeezedRight);

        var available = Available();
        var wantLeft = left ? Math.Max(MinLeft, state.LeftRatio is { } l ? l * width : DefaultLeft) : 0;
        var wantRight = right ? Math.Max(MinRight, state.RightRatio is { } r ? r * width : DefaultRight) : 0;
        var center = available - wantLeft - wantRight;
        if (center < MinCenter)
        {
            // Shrink the side zones in proportion to how far each is above its minimum; the chat keeps its minimum.
            var deficit = MinCenter - center;
            double slackLeft = left ? wantLeft - MinLeft : 0, slackRight = right ? wantRight - MinRight : 0;
            var slack = slackLeft + slackRight;
            if (slack > 0)
            {
                wantLeft -= deficit * slackLeft / slack;
                wantRight -= deficit * slackRight / slack;
            }
            center = available - wantLeft - wantRight;
        }
        return new ZoneLayout(left, right, wantLeft, center, wantRight, left ? Splitter : 0, right ? Splitter : 0, squeezedLeft, squeezedRight);
    }

    /// <summary>
    /// The person sets a side zone to <paramref name="pixels"/> (a drag or a key): kept within the zone's minimum
    /// and what the chat and the other zone leave over, and remembered as a fraction of the window.
    /// Returns the width that was applied (0 when the zone is not shown).
    /// </summary>
    public static double Resize(WorkspaceLayoutState state, WorkspaceSide side, double pixels, double width, WorkspaceSide lastOpened = WorkspaceSide.Right)
    {
        var now = Compute(state, width, lastOpened);
        if (!now.Shown(side) || !double.IsFinite(pixels)) return now.Width(side);
        var other = side == WorkspaceSide.Left ? now.Right : now.Left;
        var room = width - now.LeftSplitter - now.RightSplitter - MinCenter - other;
        var applied = Math.Clamp(pixels, Min(side), Math.Max(Min(side), room));
        applied = Math.Min(applied, MaxRatio * width);
        applied = Math.Max(applied, Min(side));
        var ratio = Math.Round(Math.Clamp(applied / width, MinRatio, MaxRatio), 4);
        if (side == WorkspaceSide.Left) state.LeftRatio = ratio;
        else state.RightRatio = ratio;
        return applied;
    }

    /// <summary>Back to the default width of a side zone (a double click on its splitter).</summary>
    public static void Reset(WorkspaceLayoutState state, WorkspaceSide side)
    {
        if (side == WorkspaceSide.Left) state.LeftRatio = null;
        else state.RightRatio = null;
    }
}
