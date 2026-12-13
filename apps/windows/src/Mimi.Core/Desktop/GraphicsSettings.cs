using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Desktop;

/// <summary>The game-style graphics presets of the "กราฟิก" page (WP4 §7).</summary>
public enum GraphicsPreset
{
    Low,
    Medium,
    High,
    Custom,
}

/// <summary>
/// This computer's graphics choices (WP4): how fast the 3D character draws, at what resolution and
/// whether it stops when nobody can see it, whether the stage breathes and WinUI transitions play,
/// and how much memory decoded pictures may keep. GPU-bound, so it lives in the local config.json
/// only — never in the synced <c>ui</c> settings. (Which chats show 2D or 3D stays per agent/chat;
/// that choice is not here.) The app replaces <see cref="Current"/> with the saved one at launch
/// and raises <see cref="Changed"/> after every edit.
/// </summary>
public sealed class GraphicsSettings
{
    public const long MB = 1024L * 1024;

    /// <summary>3D frame rates on offer; 0 means unlimited (the display's own rate).</summary>
    public static readonly int[] FpsChoices = [15, 30, 60, 0];

    public GraphicsPreset Preset { get; set; } = GraphicsPreset.Medium;
    /// <summary>Frames per second for the VRM stage; 0 = unlimited.</summary>
    public int Fps3D { get; set; } = 30;
    /// <summary>The 3D drawing resolution as a share of the screen's (0.5–1).</summary>
    public double RenderScale { get; set; } = 0.75;
    /// <summary>MSAA on the 3D canvas (a page reload is needed to change it).</summary>
    public bool Antialias { get; set; }
    /// <summary>Stop drawing the character when the window is minimised, covered or not the current page. Always on in Low/Medium.</summary>
    public bool PauseWhenHidden { get; set; } = true;
    /// <summary>WinUI transitions (the stage pictures' fades).</summary>
    public bool WinUiAnimations { get; set; } = true;
    /// <summary>The stage character's breathing motion.</summary>
    public bool MovingBackground { get; set; } = true;
    /// <summary>Pages and cards sliding in, cards lifting under the pointer, a fuller breath (High).</summary>
    public bool RichMotion { get; set; }
    /// <summary>The decoded-picture cache budget in bytes.</summary>
    public long ImageCacheBytes { get; set; } = 150 * MB;
    /// <summary>The GPU-based default has been picked once, so later launches keep the person's choice.</summary>
    public bool Initialized { get; set; }

    /// <summary>The live settings (the app swaps in the saved ones at launch).</summary>
    public static GraphicsSettings Current { get; set; } = new();

    /// <summary>Raised after any edit (the stage, the 3D view and the picture cache listen).</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Changed?.Invoke();

    /// <summary>One preset's values: (fps, scale, antialias, pause-when-hidden, WinUI animations, moving background, rich motion, picture cache).</summary>
    private static (int Fps, double Scale, bool Antialias, bool Pause, bool WinUi, bool Moving, bool Rich, long Cache) PresetValues(GraphicsPreset preset) => preset switch
    {
        GraphicsPreset.Low => (15, 0.5, false, true, false, false, false, 96 * MB),
        GraphicsPreset.High => (60, 1.0, true, false, true, true, true, 250 * MB),
        _ => (30, 0.75, false, true, true, true, false, 150 * MB),
    };

    /// <summary>Applies a preset's values (Custom only renames: the values stay as they are).</summary>
    public void ApplyPreset(GraphicsPreset preset)
    {
        if (preset != GraphicsPreset.Custom)
        {
            (Fps3D, RenderScale, Antialias, PauseWhenHidden, WinUiAnimations, MovingBackground, RichMotion, ImageCacheBytes) = PresetValues(preset);
        }
        Preset = preset;
        Normalize();
        RaiseChanged();
    }

    /// <summary>Whether the values are exactly a preset's (so its button can stay lit).</summary>
    public bool Matches(GraphicsPreset preset)
    {
        if (preset == GraphicsPreset.Custom) return Preset == GraphicsPreset.Custom;
        var (fps, scale, antialias, pause, winUi, moving, rich, cache) = PresetValues(preset);
        return Fps3D == fps && RenderScale == scale && Antialias == antialias
            && PauseWhenHidden == pause && WinUiAnimations == winUi
            && MovingBackground == moving && RichMotion == rich && ImageCacheBytes == cache;
    }

    /// <summary>A hand edit on the page: the preset becomes Custom (values unchanged).</summary>
    public void MarkCustom()
    {
        Preset = GraphicsPreset.Custom;
        Normalize();
        RaiseChanged();
    }

    /// <summary>Keeps every value inside what the page can offer; Low/Medium always pause when hidden.</summary>
    public void Normalize()
    {
        if (!FpsChoices.Contains(Fps3D)) Fps3D = 30;
        RenderScale = Math.Clamp(RenderScale, 0.5, 1.0);
        ImageCacheBytes = Math.Clamp(ImageCacheBytes, 32 * MB, 512 * MB);
        if (Preset is GraphicsPreset.Low or GraphicsPreset.Medium) PauseWhenHidden = true;
    }

    /// <summary>
    /// The preset a fresh install should start with, from the adapter's name and video memory:
    /// integrated graphics get Low, a 4 GB card (the GTX 1050 Ti class) Medium, 8 GB and up High.
    /// </summary>
    public static GraphicsPreset RecommendedFor(string? gpuName, ulong vramBytes)
    {
        var name = (gpuName ?? "").ToLowerInvariant();
        var integrated = name.Length == 0
            || (name.Contains("intel") && !name.Contains("arc"))
            || name.Contains("microsoft basic")
            || name.Contains("basic render")
            || name.Contains("remote display")
            || name.Contains("radeon(tm) graphics");
        if (integrated) return GraphicsPreset.Low;
        var gb = vramBytes / (1024.0 * 1024 * 1024);
        if (gb >= 7.5) return GraphicsPreset.High;
        if (gb >= 3) return GraphicsPreset.Medium;
        return GraphicsPreset.Low;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, Options) as JsonObject ?? [];

    public static GraphicsSettings FromJson(JsonNode? node)
    {
        GraphicsSettings? settings = null;
        try
        {
            settings = node?.Deserialize<GraphicsSettings>(Options);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // a damaged graphics block falls back to the balanced defaults
        }
        var result = settings ?? new GraphicsSettings();
        // A config saved before there was rich motion: whoever chose High gets it.
        if (result.Preset == GraphicsPreset.High && node is JsonObject saved && !saved.ContainsKey("richMotion")) result.RichMotion = true;
        result.Normalize();
        return result;
    }
}
