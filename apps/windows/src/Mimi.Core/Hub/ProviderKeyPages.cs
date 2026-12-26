namespace Mimi.Core.Hub;

/// <summary>Where a person gets an API key, for the providers most people start with (the core's list: providers/curated.ts).</summary>
public static class ProviderKeyPages
{
    /// <summary>The one to suggest to somebody with no key: it has a free tier.</summary>
    public const string First = "google";

    private static readonly Dictionary<string, Uri> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = new("https://aistudio.google.com/apikey"),
        ["openrouter"] = new("https://openrouter.ai/settings/keys"),
        ["groq"] = new("https://console.groq.com/keys"),
        ["anthropic"] = new("https://console.anthropic.com/settings/keys"),
        ["openai"] = new("https://platform.openai.com/api-keys"),
        ["deepseek"] = new("https://platform.deepseek.com/api_keys"),
        ["xai"] = new("https://console.x.ai/team/default/api-keys"),
    };

    public static Uri? Of(string? provider) => Pages.GetValueOrDefault(provider?.Trim() ?? "");
}
