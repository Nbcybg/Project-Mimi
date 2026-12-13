using Mimi.Core.Desktop;
using Mimi.Core.Net;

namespace Mimi.Core.Tests;

/// <summary>
/// WP4's graphics choices without a window: the presets and what they bundle, the GPU-based first
/// preset, the clamps, the picture-cache budget shrinking at runtime, and the settings surviving
/// a config write/read round-trip (per machine, in config.json).
/// </summary>
public class GraphicsSettingsTests
{
    private const long MB = GraphicsSettings.MB;

    [Fact]
    public void Low_saves_the_most_and_always_pauses()
    {
        var settings = new GraphicsSettings();
        settings.ApplyPreset(GraphicsPreset.Low);
        Assert.Equal(GraphicsPreset.Low, settings.Preset);
        Assert.Equal(15, settings.Fps3D);
        Assert.Equal(0.5, settings.RenderScale);
        Assert.False(settings.Antialias);
        Assert.True(settings.PauseWhenHidden);
        Assert.False(settings.WinUiAnimations);
        Assert.False(settings.MovingBackground);
        Assert.Equal(96 * MB, settings.ImageCacheBytes);
        Assert.True(settings.Matches(GraphicsPreset.Low));
    }

    [Fact]
    public void Medium_is_the_balanced_default()
    {
        var settings = new GraphicsSettings();
        settings.ApplyPreset(GraphicsPreset.Medium);
        Assert.Equal(30, settings.Fps3D);
        Assert.Equal(0.75, settings.RenderScale);
        Assert.False(settings.Antialias);
        Assert.True(settings.PauseWhenHidden);
        Assert.True(settings.WinUiAnimations);
        Assert.True(settings.MovingBackground);
        Assert.Equal(150 * MB, settings.ImageCacheBytes);
        Assert.True(settings.Matches(GraphicsPreset.Medium));
        Assert.False(settings.Matches(GraphicsPreset.High));
    }

    [Fact]
    public void High_is_smooth_and_may_keep_drawing_unseen()
    {
        var settings = new GraphicsSettings();
        settings.ApplyPreset(GraphicsPreset.High);
        Assert.Equal(60, settings.Fps3D);
        Assert.Equal(1.0, settings.RenderScale);
        Assert.True(settings.Antialias);
        Assert.False(settings.PauseWhenHidden);
        Assert.True(settings.MovingBackground);
        Assert.True(settings.RichMotion);
        Assert.Equal(250 * MB, settings.ImageCacheBytes);
    }

    [Fact]
    public void A_High_saved_before_rich_motion_gets_it()
    {
        var old = GraphicsSettings.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"preset":2,"fps3D":60,"renderScale":1,"antialias":true,"pauseWhenHidden":false,"imageCacheBytes":262144000}"""));
        Assert.Equal(GraphicsPreset.High, old.Preset);
        Assert.True(old.RichMotion);
        Assert.True(old.Matches(GraphicsPreset.High));
    }

    [Fact]
    public void A_hand_edit_turns_the_preset_custom_and_keeps_other_values()
    {
        var settings = new GraphicsSettings();
        settings.ApplyPreset(GraphicsPreset.Medium);
        settings.Fps3D = 60;
        settings.MarkCustom();
        Assert.Equal(GraphicsPreset.Custom, settings.Preset);
        Assert.Equal(60, settings.Fps3D);
        Assert.Equal(0.75, settings.RenderScale);
        Assert.False(settings.Matches(GraphicsPreset.Medium));
        Assert.True(settings.Matches(GraphicsPreset.Custom));
    }

    [Fact]
    public void Custom_renames_without_changing_values()
    {
        var settings = new GraphicsSettings();
        settings.ApplyPreset(GraphicsPreset.High);
        settings.ApplyPreset(GraphicsPreset.Custom);
        Assert.Equal(GraphicsPreset.Custom, settings.Preset);
        Assert.Equal(60, settings.Fps3D);
        Assert.True(settings.Antialias);
    }

    [Fact]
    public void Values_stay_inside_what_the_page_can_offer()
    {
        var settings = new GraphicsSettings { Fps3D = 144, RenderScale = 2.5, ImageCacheBytes = 5 * MB };
        settings.Normalize();
        Assert.Equal(30, settings.Fps3D);
        Assert.Equal(1.0, settings.RenderScale);
        Assert.Equal(32 * MB, settings.ImageCacheBytes);

        settings.ImageCacheBytes = 2_000 * MB;
        settings.Normalize();
        Assert.Equal(512 * MB, settings.ImageCacheBytes);
    }

    [Fact]
    public void Low_and_medium_cannot_turn_off_pause_when_unseen()
    {
        foreach (var preset in new[] { GraphicsPreset.Low, GraphicsPreset.Medium })
        {
            var settings = new GraphicsSettings();
            settings.ApplyPreset(preset);
            settings.PauseWhenHidden = false;
            settings.Normalize();
            Assert.True(settings.PauseWhenHidden, preset.ToString());
        }
    }

    [Theory]
    // name, VRAM bytes, expected first preset
    [InlineData("NVIDIA GeForce GTX 1050 Ti", 4_294_000_000UL, GraphicsPreset.Medium)]
    [InlineData("NVIDIA GeForce RTX 4070", 12_884_000_000UL, GraphicsPreset.High)]
    [InlineData("AMD Radeon RX 7800 XT", 17_179_000_000UL, GraphicsPreset.High)]
    [InlineData("NVIDIA GeForce GT 1030", 2_147_000_000UL, GraphicsPreset.Low)]
    [InlineData("Intel(R) UHD Graphics 620", 0UL, GraphicsPreset.Low)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", 8_589_000_000UL, GraphicsPreset.Low)]
    [InlineData("Microsoft Basic Render Driver", 0UL, GraphicsPreset.Low)]
    [InlineData("", 0UL, GraphicsPreset.Low)]
    [InlineData(null, 0UL, GraphicsPreset.Low)]
    public void The_first_preset_follows_the_gpu(string? name, ulong vram, GraphicsPreset expected) =>
        Assert.Equal(expected, GraphicsSettings.RecommendedFor(name, vram));

    [Fact]
    public void Intel_arc_is_a_discrete_card_not_integrated()
    {
        Assert.Equal(GraphicsPreset.Medium, GraphicsSettings.RecommendedFor("Intel(R) Arc(TM) A750", 8_589_000_000UL - 1_000_000_000UL));
    }

    [Fact]
    public void Shrinking_the_picture_budget_evicts_oldest_first()
    {
        var cache = new LruCache<string>(capacity: 90);
        cache.Set("a", "A", 30);
        cache.Set("b", "B", 30);
        cache.Set("c", "C", 30);
        // The graphics page lowers the budget (150 MB was the old fixed cap): "a" goes first.
        cache.SetCapacity(60);
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
        Assert.Equal(60, cache.Capacity);
        Assert.Equal(60, cache.Used);

        // Raising it again keeps what is there and lets more in.
        cache.SetCapacity(500);
        cache.Set("d", "D", 100);
        Assert.True(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("d", out _));
    }

    [Fact]
    public void Graphics_survive_a_config_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mimi-gfx-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var home = Path.Combine(dir, "home");
            var config = AppConfig.Defaults(home);
            config.Graphics.ApplyPreset(GraphicsPreset.High);
            config.Graphics.Fps3D = 0; // unlimited, by hand
            config.Graphics.MarkCustom();
            config.Graphics.Initialized = true;
            var file = Path.Combine(dir, "config.json");
            config.Write(file);

            var read = AppConfig.Read(file, home);
            Assert.Equal(GraphicsPreset.Custom, read.Graphics.Preset);
            Assert.Equal(0, read.Graphics.Fps3D);
            Assert.True(read.Graphics.Antialias);
            Assert.True(read.Graphics.Initialized);
            Assert.Equal(250 * MB, read.Graphics.ImageCacheBytes);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_missing_or_damaged_graphics_block_falls_back_to_balanced()
    {
        var fresh = GraphicsSettings.FromJson(null);
        Assert.Equal(GraphicsPreset.Medium, fresh.Preset);
        Assert.True(fresh.PauseWhenHidden);

        var damaged = GraphicsSettings.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"fps3D":"fast","preset":99}"""));
        Assert.Equal(GraphicsPreset.Medium, damaged.Preset);
    }
}
