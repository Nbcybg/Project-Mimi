using System.Runtime.CompilerServices;
using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>Themes from JSON files: what is accepted, and that everything else is refused with its reason.</summary>
public sealed class ThemePaletteTests : IDisposable
{
    private const string Good = """{ "name": "Ocean", "base": "light", "colors": { "Bg": "#102030", "AccentSoft": "#80ABCDEF" } }""";

    private readonly string folder = Directory.CreateTempSubdirectory("mimi-themes-").FullName;

    public ThemePaletteTests() => Loc.Set("en");

    public void Dispose()
    {
        Loc.Set(Loc.DefaultLanguage);
        Directory.Delete(folder, recursive: true);
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void A_theme_lies_over_its_base()
    {
        var theme = ThemePalette.Parse("ocean", Good);
        Assert.Equal(("ocean", "Ocean", "light"), (theme.Id, theme.Name, theme.Base));
        Assert.Equal(0xFF102030u, theme.ColorOf("Bg"));
        Assert.Equal(0x80ABCDEFu, theme.ColorOf("AccentSoft"));
        Assert.Equal(ThemePalette.BuiltIn["Ink"].Light, theme.ColorOf("Ink"));
    }

    [Fact]
    public void The_built_in_themes_leave_windows_controls_as_they_were()
    {
        Assert.Equal((0xFF2563EBu, 0xFFFFFFFFu, 0xFF9DBBFFu), (ControlColors.For("dark", null).Fill, ControlColors.For("dark", null).Ink, ControlColors.For("dark", null).Link));
        Assert.Equal((0xFF2459E8u, 0xFFFFFFFFu, 0xFF1D4ED8u), (ControlColors.For("light", null).Fill, ControlColors.For("light", null).Ink, ControlColors.For("light", null).Link));
        // A theme file that does not touch the accent does not touch them either.
        var plain = ThemePalette.Parse("plain", """{ "name": "P", "base": "dark", "colors": { "Bg": "#000000" } }""");
        Assert.Equal(ControlColors.For("dark", null), ControlColors.For("dark", plain));
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Words_of_the_built_in_themes_can_be_read(string theme)
    {
        (string Ink, string On)[] pairs =
        [
            ("Ink", "Bg"), ("Ink", "Panel"), ("Ink2", "Raised"), ("Muted", "Bg"), ("Muted", "Panel"), ("Faint", "Bg"), ("Faint", "Panel"),
            ("AccentText", "Panel"), ("AccentText", "Raised"), ("AccentInk", "Accent"), ("StrongInk", "Strong"), ("Ink", "User"),
        ];
        foreach (var (ink, on) in pairs)
        {
            var ratio = Contrast(ThemePalette.BuiltInColor(ink, theme), ThemePalette.BuiltInColor(on, theme));
            Assert.True(ratio >= 4.5, $"{theme}: {ink} on {on} is {ratio:0.00}:1");
        }
    }

    /// <summary>The chat's buttons and small words float over any picture the person picks: read them over white and over black.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Words_that_float_over_a_picture_can_be_read(string theme)
    {
        foreach (var (ink, on) in new[] { ("GlassInk", "GlassButton"), ("GlassInk", "SoloTx"), ("SoloTime", "Glass"), ("SoloUserTime", "Glass"), ("Muted", "Glass") })
        {
            foreach (var picture in new[] { 0xFFFFFFFFu, 0xFF000000u })
            {
                var ratio = Contrast(ThemePalette.BuiltInColor(ink, theme), Over(ThemePalette.BuiltInColor(on, theme), picture));
                Assert.True(ratio >= 4.5, $"{theme}: {ink} on {on} over {picture:X8} is {ratio:0.00}:1");
            }
        }
    }

    private static uint Over(uint top, uint below)
    {
        var alpha = (top >> 24) / 255.0;
        uint Part(int shift) => (uint)Math.Round((((top >> shift) & 0xFF) * alpha) + (((below >> shift) & 0xFF) * (1 - alpha)));
        return 0xFF000000 | (Part(16) << 16) | (Part(8) << 8) | Part(0);
    }

    private static double Contrast(uint first, uint second)
    {
        static double Light(uint argb)
        {
            static double Part(uint value) => value / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            return (0.2126 * Part((argb >> 16) & 0xFF)) + (0.7152 * Part((argb >> 8) & 0xFF)) + (0.0722 * Part(argb & 0xFF));
        }
        var (a, b) = (Light(first), Light(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Fact]
    public void A_themes_accent_colours_windows_controls()
    {
        var theme = ThemePalette.Parse("a", """{ "name": "A", "base": "dark", "colors": { "Accent": "#5FB8E8", "AccentInk": "#06202F", "AccentText": "#9AD4F2" } }""");
        var colors = ControlColors.For("dark", theme);
        Assert.Equal((0xFF5FB8E8u, 0xFF06202Fu, 0xFF9AD4F2u), (colors.Fill, colors.Ink, colors.Link));
        Assert.Equal((0xE65FB8E8u, 0xCC5FB8E8u), (colors.FillHover, colors.FillPressed));
        Assert.Equal(0xB206202Fu, colors.InkPressed);
        // Only the accent: the ink is the base's, and the links take the accent.
        var only = ControlColors.For("light", ThemePalette.Parse("b", """{ "name": "B", "base": "light", "colors": { "Accent": "#123456" } }"""));
        Assert.Equal((0xFF123456u, ThemePalette.BuiltIn["AccentInk"].Light, 0xFF123456u), (only.Fill, only.Ink, only.Link));
    }

    [Theory]
    [InlineData("{ \"name\": \"A\", ", "Not valid JSON (line 1")]
    [InlineData("{ \"name\": \"A\" } // note", "Not valid JSON")]
    [InlineData("[1, 2]", "one JSON object")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "#000000" }, "font": "x" }""", "Unknown field \"font\"")]
    [InlineData("""{ "name": "A", "name": "B", "base": "dark", "colors": { "Bg": "#000000" } }""", "\"name\" is written twice")]
    [InlineData("""{ "base": "dark", "colors": { "Bg": "#000000" } }""", "\"name\" must be")]
    [InlineData("""{ "name": "  ", "base": "dark", "colors": { "Bg": "#000000" } }""", "\"name\" must be")]
    [InlineData("""{ "name": 5, "base": "dark", "colors": { "Bg": "#000000" } }""", "\"name\" must be")]
    [InlineData("""{ "name": "A name that goes on far past the forty characters", "base": "dark", "colors": { "Bg": "#000000" } }""", "1–40 characters")]
    [InlineData("""{ "name": "A", "colors": { "Bg": "#000000" } }""", "\"base\" must be")]
    [InlineData("""{ "name": "A", "base": "blue", "colors": { "Bg": "#000000" } }""", "\"base\" must be")]
    [InlineData("""{ "name": "A", "base": "dark" }""", "\"colors\" must be")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": {} }""", "\"colors\" must be")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": ["#000000"] }""", "\"colors\" must be")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Background": "#000000" } }""", "Unknown colour name \"Background\"")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "bg": "#000000" } }""", "Unknown colour name \"bg\"")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "#000000", "Bg": "#111111" } }""", "\"Bg\" is written twice")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "red" } }""", "Colour \"Bg\" must be written")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "#FFF" } }""", "Colour \"Bg\" must be written")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "#GG0000" } }""", "Colour \"Bg\" must be written")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": "#000000\n" } }""", "Colour \"Bg\" must be written")]
    [InlineData("""{ "name": "A", "base": "dark", "colors": { "Bg": 0 } }""", "Colour \"Bg\" must be written")]
    public void A_wrong_file_is_refused_with_the_reason(string json, string reason)
    {
        var error = Assert.Throws<FormatException>(() => ThemePalette.Parse("ocean", json));
        Assert.Contains(reason, error.Message);
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("Light")]
    [InlineData("my theme")]
    [InlineData("ธีม")]
    public void A_file_name_that_cannot_be_an_id_is_refused(string id) =>
        Assert.Contains("file name", Assert.Throws<FormatException>(() => ThemePalette.Parse(id, Good)).Message);

    [Fact]
    public void The_reason_is_in_the_apps_language()
    {
        Loc.Set("th");
        var error = Assert.Throws<FormatException>(() => ThemePalette.Parse("ocean", """{ "name": "A", "base": "dark", "colors": { "X": "#000000" } }"""));
        Assert.Equal("ไม่รู้จักชื่อสี \"X\"", error.Message);
    }

    [Fact]
    public void A_folder_gives_the_themes_that_work_and_the_reason_for_each_that_does_not()
    {
        File.WriteAllText(Path.Combine(folder, "b.json"), Good);
        File.WriteAllText(Path.Combine(folder, "a.json"), Good.Replace("Ocean", "First"), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{");
        File.WriteAllText(Path.Combine(folder, "huge.json"), new string(' ', ThemePalette.MaxBytes + 1));
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a theme");

        var found = ThemePalette.Load(folder);

        Assert.Equal(["First", "Ocean"], found.Themes.Select(theme => theme.Name));
        Assert.Equal(["broken.json", "huge.json"], found.Rejected.Select(refused => refused.File));
        Assert.Contains("Not valid JSON", found.Rejected[0].Reason);
        Assert.Contains("64 KB", found.Rejected[1].Reason);
    }

    [Fact]
    public void No_folder_means_no_themes_and_no_complaint()
    {
        var found = ThemePalette.Load(Path.Combine(folder, "missing"));
        Assert.Empty(found.Themes);
        Assert.Empty(found.Rejected);
    }

    [Theory]
    [InlineData("ocean.json", "Ocean")]
    [InlineData("sunset.json", "Sunset (peach)")]
    public void The_example_themes_of_the_repository_load(string file, string name) =>
        Assert.Equal(name, ThemePalette.Read(Path.GetFullPath(Path.Combine(Here(), "..", "..", "themes", file))).Name);

    [Fact]
    public void The_chosen_theme_and_language_are_remembered_and_themes_survive_sign_out()
    {
        var file = Path.Combine(folder, "config.json");
        var config = AppConfig.Defaults(folder);
        Assert.Equal(("", "th"), (config.Palette, config.Language));
        config.Palette = "ocean";
        config.Language = "en";
        config.Write(file);

        var read = AppConfig.Read(file, folder);

        Assert.Equal(("ocean", "en"), (read.Palette, read.Language));
        var folders = AppFolders.For(Path.Combine(folder, "roaming"), Path.Combine(folder, "local"));
        Assert.StartsWith(folders.Root, folders.ThemesDir);
        Assert.False(folders.ThemesDir.StartsWith(folders.Cache, StringComparison.OrdinalIgnoreCase));
    }
}
