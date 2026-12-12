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

/// <summary>How hard the model thinks. "" is the model's own default.</summary>
public static class ChatEfforts
{
    public const string Default = "";
    public const string Low = "low";
    public const string High = "high";
    public const string Max = "max";

    public static readonly IReadOnlyList<string> All = [Default, Low, High, Max];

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
}
