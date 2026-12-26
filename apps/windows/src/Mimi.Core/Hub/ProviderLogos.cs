namespace Mimi.Core.Hub;

/// <summary>
/// Which shipped logo (`Assets/Providers/<id>.png`, rendered from the web SVGs) identifies a
/// provider. Curated ids keep their own name; plan/runtime provider ids alias to their card
/// (`chatgpt-plan` → `chatgpt`, `antigravity` → `google-ultra`), and a multi-key instance
/// (`openai-2`) resolves to its card (`openai`). Anything else returns "" and the row draws
/// a monogram instead — the same fallback as the web UI.
/// </summary>
public static class ProviderLogos
{
    private static readonly string[] Known =
    [
        "anthropic", "openai", "google", "google-g", "azure", "amazon-bedrock", "xai", "meta", "zai", "deepseek",
        "nvidia", "minimax", "moonshotai", "alibaba", "cohere", "cerebras", "digitalocean", "fireworks-ai",
        "groq", "huggingface", "mistral", "ollama-cloud", "openrouter", "vultr", "venice", "vercel",
        "opencode", "togetherai", "github-copilot", "chatgpt", "claude-agent", "opencode-go",
        "ollama", "lmstudio", "vllm", "google-ultra",
        // Search services.
        "brave", "duckduckgo", "bing", "exa", "tavily", "searchapi",
    ];

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["chatgpt-plan"] = "chatgpt",
        ["claude-subscription"] = "claude-agent",
        ["claude-acp"] = "claude-agent",
        ["claude-plan"] = "claude-agent",
        ["antigravity"] = "google-ultra",
        ["antigravity-cli"] = "google-ultra",
        ["gemini-cli"] = "google",
        ["codex-acp"] = "openai",
        ["copilot-cli"] = "github-copilot",
    };

    /// <summary>The logo id for a provider, card, runtime or instance id; "" when none ships.</summary>
    public static string ForId(string id)
    {
        if (id.Length == 0) return "";
        if (Aliases.TryGetValue(id, out var alias)) return alias;
        var stripped = StripInstanceSuffix(id);
        if (Aliases.TryGetValue(stripped, out var strippedAlias)) return strippedAlias;
        return Known.Contains(stripped) ? stripped : "";
    }

    /// <summary>
    /// The tile background colour for a logo id: the brand colour the web tile uses
    /// (white glyph on brand colour). "" = no brand colour known; the tile stays light.
    /// </summary>
    public static string BrandColor(string logoId) => logoId switch
    {
        "deepseek" => "#4D6BFE",
        "claude-agent" or "claude" => "#D97757",
        "google-g" or "google" or "google-ultra" => "#4285F4",
        "anthropic" => "#181818",
        "meta" => "#0082FB",
        "openai" or "chatgpt" or "zai" or "opencode-go" or "opencode" => "#000000",
        "groq" => "#F55036",
        _ => "",
    };

    /// <summary>
    /// The model-family logo for a model ref or bare model name: DeepSeek models show the
    /// whale even through a gateway, Claude the orange starburst (not Anthropic's "A",
    /// which is only the provider-group header), Gemini the square Google "G". Unknown
    /// families fall back to the provider's own logo, then "" (monogram).
    /// </summary>
    public static string FamilyForModel(string modelRefOrName)
    {
        var name = modelRefOrName;
        var slash = name.IndexOf('/');
        var provider = slash > 0 ? name[..slash] : "";
        if (slash > 0) name = name[(slash + 1)..];
        var lower = name.ToLowerInvariant();
        if (lower.StartsWith("deepseek")) return "deepseek";
        if (lower.StartsWith("claude")) return "claude-agent";
        if (lower.StartsWith("gemini")) return "google-g";
        if (lower.StartsWith("gpt") || lower.StartsWith("text-embedding") || lower.StartsWith("tts")) return "openai";
        if (lower.StartsWith("glm")) return "zai";
        if (lower.StartsWith("llama")) return "meta";
        var logo = ForId(provider);
        // A provider group header wants its own mark; in a tile 22px wide the long Google
        // wordmark is unreadable, so Google providers use the square G here too.
        return logo is "google" or "google-ultra" ? "google-g" : logo;
    }

    /// <summary>The provider-group header logo: the provider's own mark (Google → the square G for small tiles).</summary>
    public static string ProviderLogo(string providerId)
    {
        var logo = ForId(providerId);
        return logo is "google" or "google-ultra" ? "google-g" : logo;
    }

    /// <summary>Optical-centre shift of a glyph, as a fraction of the image size (web tile transforms, mirrored).</summary>
    public static (double X, double Y) OpticalShift(string logoId) => logoId switch
    {
        "deepseek" => (0.031, 0.031),
        "claude-agent" or "claude" => (-0.016, 0.018),
        "google-g" => (0.014, -0.018),
        "anthropic" => (0.012, -0.023),
        "groq" => (-0.023, 0.015),
        "meta" => (0.009, 0.001),
        _ => (0, 0),
    };

    /// <summary><c>openai-2</c> → <c>openai</c>; an id without a trailing <c>-&lt;number&gt;</c> is itself.</summary>
    private static string StripInstanceSuffix(string id)
    {
        var dash = id.LastIndexOf('-');
        if (dash <= 0 || dash == id.Length - 1) return id;
        return id[(dash + 1)..].All(char.IsDigit) ? id[..dash] : id;
    }
}
