namespace Mimi.Core.Desktop;

/// <summary>How much a session may do without asking, strictest first (the plan's table). Ids are what config.json keeps.</summary>
public static class ChatModes
{
    public const string Plan = "plan";
    public const string Manual = "manual";
    public const string Auto = "auto";
    public const string Build = "build";
    public const string Bypass = "bypass";

    public static readonly IReadOnlyList<string> All = [Plan, Manual, Auto, Build, Bypass];

    /// <summary>Not the loosest: bypass is never the default.</summary>
    public const string Default = Build;

    public static string Normalize(string? id) => id is not null && All.Contains(id) ? id : Default;
}

/// <summary>How hard the model thinks. "" is the model's own default. The rest mirrors protocol.ts REASONING_EFFORTS.</summary>
public static class ChatEfforts
{
    public const string Default = "";
    public const string None = "none";
    public const string Minimal = "minimal";
    public const string Low = "low";
    public const string Medium = "medium";
    public const string High = "high";
    public const string XHigh = "xhigh";
    public const string Max = "max";

    public static readonly IReadOnlyList<string> All = [Default, None, Minimal, Low, Medium, High, XHigh, Max];

    public static string Normalize(string? id) => id is not null && All.Contains(id) ? id : Default;
}

/// <summary>How the reply to the next message should be written (sent with it; the core adds one line to the prompt). "" = the model's own way.</summary>
public static class ChatStyles
{
    public const string Default = "";
    public const string Concise = "concise";
    public const string Detailed = "detailed";
    public const string Learning = "learning";

    public static readonly IReadOnlyList<string> All = [Default, Concise, Detailed, Learning];

    public static string Normalize(string? id) => id is not null && All.Contains(id) ? id : Default;
}

/// <summary>Newest-first lists with a cap and no repeats (the folders and the models picked lately).</summary>
public static class RecentList
{
    public const int MaxModels = 5;
    public const int MaxFolders = 12;

    /// <summary>Puts <paramref name="item"/> first, drops an earlier copy (ignoring case) and cuts the list to <paramref name="max"/>.</summary>
    public static void Touch(List<string> list, string item, int max)
    {
        if (string.IsNullOrWhiteSpace(item)) return;
        list.RemoveAll(existing => string.Equals(existing, item, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, item);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }
}

/// <summary>
/// The extensions menu of the chat: which MCP servers and skills a session may use. The list keeps what is switched OFF, so a server or
/// skill added later starts on. A key is the kind and the name ("mcp:browse", "skill:review").
/// </summary>
public static class ExtensionChoice
{
    public const int MaxOff = 400;

    public static string Mcp(string name) => $"mcp:{name}";

    public static string Skill(string name) => $"skill:{name}";

    public static bool IsOn(IReadOnlyList<string> off, string key) => !off.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Switches one extension on or off; returns whether it is on now.</summary>
    public static bool Toggle(List<string> off, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return true;
        var at = off.FindIndex(existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            off.RemoveAt(at);
            return true;
        }
        if (off.Count < MaxOff) off.Add(key);
        return false;
    }
}

/// <summary>One group of the model picker: a heading ("" for none) and its models as (ref, label).</summary>
public sealed record ModelGroup(string Heading, IReadOnlyList<(string Ref, string Label)> Models);

/// <summary>One model as the grouped picker row shows it: type and USD/1M price from the settings view.
/// <see cref="Input"/>/<see cref="Output"/> are the catalog modalities (null = the catalog does not say).</summary>
public sealed record PickerModel(
    string Ref, string Label, string Provider, string ProviderLabel, string Type,
    double? CostInput, double? CostOutput, double? CostCacheRead, bool? Reasoning)
{
    /// <summary>What the model takes ("text", "image", "audio"…); null when unknown.</summary>
    public IReadOnlyList<string>? Input { get; init; }
    /// <summary>What the model makes ("text", "image", "audio"…); null when unknown.</summary>
    public IReadOnlyList<string>? Output { get; init; }
}

/// <summary>A named preset as a picker row: choosing it applies the whole preset, not just its model.</summary>
public sealed record PickerPreset(string Name, string Model, string? Reasoning);

/// <summary>One section of the grouped picker, in display order: favorites, presets, recent, then providers.</summary>
/// <param name="Kind">favorites | presets | recent | provider</param>
/// <param name="ShowProvider">False only inside a provider group (the heading already says it).</param>
/// <param name="Collapsed">A provider group the person folded; its models are not listed.</param>
public sealed record ModelPickerGroup(
    string Kind, string Heading, string ProviderId,
    IReadOnlyList<PickerModel> Models, IReadOnlyList<PickerPreset> Presets,
    bool ShowProvider, bool Collapsed, int TotalCount = 0);

/// <summary>The model picker's list: a search over names, the recent ones first, the rest grouped by provider.</summary>
public static class ModelPicker
{
    /// <summary>The provider part of a "provider/model" ref ("" when there is none).</summary>
    public static string Provider(string modelRef)
    {
        var slash = modelRef.IndexOf('/');
        return slash > 0 ? modelRef[..slash] : "";
    }

    /// <summary>
    /// Groups what matches <paramref name="query"/> (every word of it must be in the label or the ref, any case).
    /// With no query the recent models come first under <paramref name="recentHeading"/>; with one the list is flat per provider
    /// so a match is not shown twice.
    /// </summary>
    public static IReadOnlyList<ModelGroup> Groups(IEnumerable<(string Ref, string Label)> models, string query, IReadOnlyList<string> recent, string recentHeading)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = models.Where(model => words.All(word => model.Label.Contains(word, StringComparison.OrdinalIgnoreCase) || model.Ref.Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        var groups = new List<ModelGroup>();
        if (words.Length == 0)
        {
            var lately = recent.Select(id => found.FirstOrDefault(model => model.Ref == id)).Where(model => model.Ref is not null).ToList();
            if (lately.Count > 0) groups.Add(new ModelGroup(recentHeading, lately));
        }
        foreach (var provider in found.GroupBy(model => Provider(model.Ref)).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            groups.Add(new ModelGroup(provider.Key, provider.OrderBy(model => model.Label, StringComparer.OrdinalIgnoreCase).ToList()));
        return groups;
    }

    /// <summary>What a model must be, take or make to be offered for a capability key — the core's
    /// MODEL_NEEDS (providers/model-requirements.ts), mirrored by the web picker's fitsCapability.
    /// Unknown catalog facts (no type / modalities) never disqualify: the core allows them too.</summary>
    private static readonly Dictionary<string, (string[]? Types, string[]? Inputs, string[] Outputs)> CapabilityNeeds = new()
    {
        ["model"] = (["chat"], null, ["text"]),
        ["small_model"] = (["chat"], null, ["text"]),
        ["web_model"] = (["chat"], null, ["text"]),
        ["vision_model"] = (["chat"], ["image", "pdf", "video"], ["text"]),
        ["transcript_model"] = (["chat", "transcription"], ["audio"], ["text"]),
        ["image_model"] = (["image"], null, ["image"]),
        ["speech_model"] = (["speech"], null, ["audio"]),
        ["video_model"] = (["video"], null, ["video"]),
    };

    /// <summary>Whether <paramref name="model"/> may be chosen for <paramref name="capability"/>
    /// (a ModelKey such as <c>vision_model</c>; anything else offers every model).</summary>
    public static bool FitsCapability(PickerModel model, string? capability)
    {
        if (capability is null || !CapabilityNeeds.TryGetValue(capability, out var need)) return true;
        if (need.Types is not null && model.Type.Length > 0 && model.Type != "—" && !need.Types.Contains(model.Type)) return false;
        if (need.Inputs is not null && model.Input is not null && !need.Inputs.Any(kind => model.Input.Contains(kind))) return false;
        if (model.Output is not null && !need.Outputs.All(kind => model.Output.Contains(kind))) return false;
        return true;
    }

    /// <summary>
    /// The full picker tree, in the order every surface shows it: search box over
    /// favorites → presets → recent (5, hidden while searching so a match never shows
    /// twice) → one collapsible group per provider. Inside a provider group the row
    /// carries no provider name (<see cref="ModelPickerGroup.ShowProvider"/> is false);
    /// the cross-provider sections keep it.
    /// </summary>
    public static IReadOnlyList<ModelPickerGroup> GroupsDetailed(
        IReadOnlyList<PickerModel> models, string query,
        IReadOnlyList<string> favorites, IReadOnlyList<PickerPreset> presets,
        IReadOnlyList<string> recent, IReadOnlyList<string> collapsedProviders,
        string favoritesHeading, string presetsHeading, string recentHeading)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Matches(PickerModel model) => words.Length == 0 || words.All(word =>
            model.Label.Contains(word, StringComparison.OrdinalIgnoreCase)
            || model.Ref.Contains(word, StringComparison.OrdinalIgnoreCase)
            || model.ProviderLabel.Contains(word, StringComparison.OrdinalIgnoreCase)
            || model.Type.Contains(word, StringComparison.OrdinalIgnoreCase));
        var byRef = new Dictionary<string, PickerModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models) byRef.TryAdd(model.Ref, model);
        PickerModel? Find(string modelRef) => byRef.TryGetValue(modelRef, out var model) ? model : null;

        var groups = new List<ModelPickerGroup>();
        var favs = favorites.Select(Find).Where(model => model is not null && Matches(model!)).Select(model => model!).DistinctBy(model => model.Ref, StringComparer.OrdinalIgnoreCase).ToList();
        if (favs.Count > 0) groups.Add(new ModelPickerGroup("favorites", favoritesHeading, "", favs, [], true, false));

        var foundPresets = presets.Where(preset =>
        {
            var model = Find(preset.Model);
            return model is not null && (Matches(model) || words.Length > 0 && words.All(word => preset.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        }).ToList();
        if (foundPresets.Count > 0) groups.Add(new ModelPickerGroup("presets", presetsHeading, "", [], foundPresets, true, false));

        if (words.Length == 0)
        {
            var lately = recent.Take(RecentList.MaxModels).Select(Find).Where(model => model is not null).Select(model => model!).ToList();
            if (lately.Count > 0) groups.Add(new ModelPickerGroup("recent", recentHeading, "", lately, [], true, false));
        }

        foreach (var provider in models.Where(Matches).GroupBy(model => model.Provider, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(group => group.First().ProviderLabel.Length > 0 ? group.First().ProviderLabel : group.Key, StringComparer.OrdinalIgnoreCase))
        {
            var collapsed = words.Length == 0 && collapsedProviders.Contains(provider.Key, StringComparer.OrdinalIgnoreCase);
            var label = provider.First().ProviderLabel.Length > 0 ? provider.First().ProviderLabel : provider.Key;
            var listed = collapsed ? new List<PickerModel>() : provider.OrderBy(model => model.Label, StringComparer.OrdinalIgnoreCase).ToList();
            groups.Add(new ModelPickerGroup("provider", label, provider.Key, listed, [], false, collapsed, provider.Count()));
        }
        return groups;
    }
}
