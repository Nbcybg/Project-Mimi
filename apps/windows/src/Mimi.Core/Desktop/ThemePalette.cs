using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mimi.Core.Desktop;

/// <summary>A theme file that was refused, and why, in the app's language.</summary>
public sealed record RejectedTheme(string File, string Reason);

/// <summary>What the themes folder holds: the files that work and the files that do not.</summary>
public sealed record ThemeFolder(IReadOnlyList<ThemePalette> Themes, IReadOnlyList<RejectedTheme> Rejected);

/// <summary>
/// A theme from a JSON file: <c>{ "name": "Ocean", "base": "dark", "colors": { "Bg": "#101820" } }</c>.
/// Colours it does not name come from its base (the built-in dark or light), which also decides how Windows' own
/// controls look. The file name without <c>.json</c> identifies it. A file with anything wrong is refused whole:
/// a theme half applied would be harder to explain than one that is not applied.
/// </summary>
public sealed partial record ThemePalette(string Id, string Name, string Base, IReadOnlyDictionary<string, uint> Colors)
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxName = 40;
    private const int MaxFiles = 100;

    /// <summary>
    /// The built-in themes, name by name: (dark, light) as AARRGGBB. White cards on a soft glow of sky, lilac and
    /// pink, or on deep navy, with a vivid blue accent (this app's own look; the web app keeps its palette). Words
    /// reach 4.5:1 on what they are written on. These names are the ones a theme file may use.
    /// </summary>
    public static IReadOnlyDictionary<string, (uint Dark, uint Light)> BuiltIn { get; } = new Dictionary<string, (uint Dark, uint Light)>(StringComparer.Ordinal)
    {
        ["Bg"] = (0xFF070B1C, 0xFFF5F7FD),
        ["Panel"] = (0xFF121833, 0xFFFFFFFF),
        ["Raised"] = (0xFF1A2146, 0xFFF0F2FA),
        ["Hover"] = (0xFF232C59, 0xFFE6EAF7),
        ["Line"] = (0xFF262F59, 0xFFE4E8F3),
        ["LineSoft"] = (0xFF1D2548, 0xFFEDF0F8),
        ["LineStrong"] = (0xFF3B4780, 0xFFCBD2E8),
        ["Ink"] = (0xFFF3F6FF, 0xFF11131C),
        ["Ink2"] = (0xFFD0D8F2, 0xFF2E3348),
        ["Muted"] = (0xFFB4BEE0, 0xFF454B63),
        ["Faint"] = (0xFFA3AED3, 0xFF555B72),
        ["Accent"] = (0xFF2563EB, 0xFF2459E8),
        ["AccentInk"] = (0xFFFFFFFF, 0xFFFFFFFF),
        ["AccentText"] = (0xFF9DBBFF, 0xFF1D4ED8),
        ["AccentSoft"] = (0x333B74FF, 0x172459E8),
        ["Ok"] = (0xFF7FCF9F, 0xFF357952),
        ["Warn"] = (0xFFE1B96C, 0xFF8D651A),
        ["Bad"] = (0xFFF08995, 0xFFC03E49),
        ["Info"] = (0xFF8DB8E8, 0xFF386FA3),
        // The web's .pill backgrounds: the same colours at 14% alpha (rgba(...,.14) over either theme's bg).
        ["OkTint"] = (0x247FCF9F, 0x243E8D5F),
        ["WarnTint"] = (0x24E1B96C, 0x24A9791F),
        ["BadTint"] = (0x24F08995, 0x24C64E58),
        ["InfoTint"] = (0x248DB8E8, 0x243970A5),
        ["Violet"] = (0xFFC3A6F2, 0xFF8460B8),
        ["User"] = (0xFF1F3270, 0xFFDDE7FF),
        ["UserLine"] = (0xFF1F3270, 0xFFDDE7FF),
        ["Code"] = (0xFF0C1128, 0xFFEEF1FA),
        ["Act"] = (0xFFD6B98C, 0xFF8C5B3F),
        // A solid label that stands out from the accent (the chosen chip, the lit page of the menu) and what is written
        // on it: near black on the light theme, near white on the dark one.
        ["Strong"] = (0xFFF3F6FF, 0xFF14161F),
        ["StrongInk"] = (0xFF0B1024, 0xFFFFFFFF),
        // The three soft pools of colour behind the window (see Ornament.Aurora): top left, right, bottom.
        ["Glow1"] = (0x571D5BFF, 0x598FD6FF),
        ["Glow2"] = (0x3D7C4DE8, 0x4DC9B8FF),
        ["Glow3"] = (0x261BB8D8, 0x40FFC4DA),
        // Chat text over a character or a background (figure-tx / glass).
        ["Glass"] = (0xE6121833, 0xF2FFFFFF),
        ["GlassUser"] = (0xF51F3270, 0xF5DDE7FF),
        // The character-chat screen (app.css .solo / html[data-mode="mobile"] .solo).
        // Dark enough by itself: the buttons float over any picture, also a white one.
        ["GlassButton"] = (0xC01E2648, 0xE6FFFFFF),
        ["GlassButtonLine"] = (0x33FFFFFF, 0x14202A55),
        ["GlassInk"] = (0xFFFFFFFF, 0xFF11131C),
        ["GlassPanel"] = (0xA6121833, 0xE0FFFFFF),
        ["SoloInput"] = (0xE6121833, 0xF5FFFFFF),
        ["SoloTx"] = (0xE6121833, 0xF5FFFFFF),
        ["SoloTxLine"] = (0x14FFFFFF, 0x0F202A55),
        ["SoloUser"] = (0xFF2563EB, 0xFF2459E8),
        ["SoloUserInk"] = (0xFFFFFFFF, 0xFFFFFFFF),
        ["SoloTime"] = (0xFFA3AED3, 0xFF555B72),
        ["SoloUserTime"] = (0xFFA3AED3, 0xFF555B72),
        ["SoloFade"] = (0xFF070B1C, 0xFFF5F7FD),
    };

    /// <summary>The colour of a name (one of <see cref="BuiltIn"/>) as AARRGGBB: this theme's, or its base's.</summary>
    public uint ColorOf(string name) => Colors.TryGetValue(name, out var own) ? own : BuiltInColor(name, Base);

    public static uint BuiltInColor(string name, string theme)
    {
        var (dark, light) = BuiltIn[name];
        return theme == "light" ? light : dark;
    }

    /// <summary>Reads one theme; a <see cref="FormatException"/> says what is wrong with it.</summary>
    public static ThemePalette Parse(string id, string json)
    {
        if (!FileId().IsMatch(id) || id.Equals("dark", StringComparison.OrdinalIgnoreCase) || id.Equals("light", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException(Loc.T("theme.bad_file_name"));
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new FormatException(Loc.T("theme.not_json", ("line", (error.LineNumber ?? 0) + 1), ("column", (error.BytePositionInLine ?? 0) + 1)), error);
        }
        using (document)
        {
            var fields = Fields(document.RootElement, Loc.T("theme.not_object"));
            if (fields.Keys.FirstOrDefault(key => key is not ("name" or "base" or "colors")) is { } unknown)
            {
                throw new FormatException(Loc.T("theme.unknown_field", ("field", unknown)));
            }
            var name = fields.TryGetValue("name", out var given) && given.ValueKind == JsonValueKind.String ? given.GetString()!.Trim() : "";
            if (name.Length is 0 or > MaxName) throw new FormatException(Loc.T("theme.name", ("limit", MaxName)));
            var from = fields.TryGetValue("base", out var chosen) && chosen.ValueKind == JsonValueKind.String ? chosen.GetString() : null;
            if (from is not ("dark" or "light")) throw new FormatException(Loc.T("theme.base"));
            if (!fields.TryGetValue("colors", out var listed)) throw new FormatException(Loc.T("theme.no_colors"));
            var colors = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var (color, value) in Fields(listed, Loc.T("theme.no_colors")))
            {
                if (!BuiltIn.ContainsKey(color)) throw new FormatException(Loc.T("theme.unknown_color", ("color", color)));
                colors[color] = Argb(value) ?? throw new FormatException(Loc.T("theme.bad_color", ("color", color)));
            }
            if (colors.Count == 0) throw new FormatException(Loc.T("theme.no_colors"));
            return new ThemePalette(id, name, from, colors);
        }
    }

    /// <summary>Reads one theme file; a <see cref="FormatException"/> says what is wrong with it.</summary>
    public static ThemePalette Read(string path)
    {
        string json;
        try
        {
            if (new FileInfo(path).Length > MaxBytes) throw new FormatException(Loc.T("theme.too_large", ("limit", MaxBytes / 1024)));
            json = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new FormatException(Loc.T("theme.unreadable", ("message", error.Message)), error);
        }
        return Parse(Path.GetFileNameWithoutExtension(path), json);
    }

    /// <summary>Every <c>.json</c> file of the folder, in name order. A folder that is not there holds nothing.</summary>
    public static ThemeFolder Load(string folder)
    {
        var themes = new List<ThemePalette>();
        var rejected = new List<RejectedTheme>();
        string[] files;
        try
        {
            files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ThemeFolder([], [new RejectedTheme(folder, Loc.T("theme.unreadable", ("message", error.Message)))]);
        }
        foreach (var path in files.Order(StringComparer.OrdinalIgnoreCase).Take(MaxFiles))
        {
            try
            {
                themes.Add(Read(path));
            }
            catch (FormatException error)
            {
                rejected.Add(new RejectedTheme(Path.GetFileName(path), error.Message));
            }
        }
        return new ThemeFolder(themes, rejected);
    }

    /// <summary>An object's members; a name written twice is refused (the reader would silently keep one).</summary>
    private static Dictionary<string, JsonElement> Fields(JsonElement element, string notAnObject)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new FormatException(notAnObject);
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in element.EnumerateObject())
        {
            if (!fields.TryAdd(member.Name, member.Value)) throw new FormatException(Loc.T("theme.twice", ("field", member.Name)));
        }
        return fields;
    }

    /// <summary>"#RRGGBB" or "#AARRGGBB" as AARRGGBB.</summary>
    private static uint? Argb(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text || !Hex().IsMatch(text)) return null;
        var number = uint.Parse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return text.Length == 7 ? 0xFF000000 | number : number;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex FileId();

    [GeneratedRegex(@"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\z")]
    private static partial Regex Hex();
}
