using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mimi.Core;

/// <summary>
/// One language: <c>Strings/&lt;code&gt;.json</c>, a flat object of key to text. Three entries describe the
/// language itself: <c>@name</c> (as shown in the language picker), <c>@direction</c> (<c>ltr</c> or
/// <c>rtl</c>: the layout of every window follows it) and <c>@culture</c> (dates).
/// </summary>
public sealed record LanguageCatalog(string Code, string Name, bool RightToLeft, string Culture, IReadOnlyDictionary<string, string> Texts)
{
    /// <summary>Reads a catalog file; a <see cref="FormatException"/> says what is wrong with it.</summary>
    public static LanguageCatalog Parse(string code, string json)
    {
        Dictionary<string, string> texts = new(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException($"{code}.json: the file must be one JSON object");
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String) throw new FormatException($"{code}.json: \"{entry.Name}\" must be a string");
                if (!texts.TryAdd(entry.Name, entry.Value.GetString()!)) throw new FormatException($"{code}.json: \"{entry.Name}\" appears twice");
            }
        }
        catch (JsonException error)
        {
            throw new FormatException($"{code}.json: not valid JSON ({error.Message})", error);
        }
        string Meta(string key) => texts.Remove(key, out var value) && value.Length > 0 ? value : throw new FormatException($"{code}.json: \"{key}\" is missing");
        var name = Meta("@name");
        var direction = Meta("@direction");
        if (direction is not ("ltr" or "rtl")) throw new FormatException($"{code}.json: \"@direction\" must be \"ltr\" or \"rtl\", not \"{direction}\"");
        var culture = Meta("@culture");
        try
        {
            _ = CultureInfo.GetCultureInfo(culture);
        }
        catch (CultureNotFoundException error)
        {
            throw new FormatException($"{code}.json: unknown \"@culture\" \"{culture}\"", error);
        }
        return new LanguageCatalog(code, name, direction == "rtl", culture, texts);
    }
}

/// <summary>
/// A value that holds words (a page definition, a list of choices): built for the language on screen and built
/// again after the language changes. A <c>static readonly</c> field would keep the first language for ever.
/// </summary>
public sealed class PerLanguage<T>(Func<T> make)
{
    private sealed record Built(LanguageCatalog Language, T Value);

    private Built? built;

    public T Value
    {
        get
        {
            var language = Loc.Current;
            var now = built;
            if (now is null || !ReferenceEquals(now.Language, language)) built = now = new Built(language, make());
            return now.Value;
        }
    }
}

/// <summary>
/// A key kept to be looked up later (<see cref="Loc.Key"/>). It is not a string, so one that is on its way to the
/// screen without <see cref="Loc.T(TextKey)"/> does not compile: a key once reached a screen reader that way.
/// </summary>
public readonly record struct TextKey(string Name)
{
    /// <summary>In an interpolated string it is the words, never the key.</summary>
    public override string ToString() => Loc.T(Name);
}

/// <summary>
/// The app's language, shared by the account's devices as <c>mimi.lang</c>. Every text on screen is a key here
/// and a line in each file of <c>Strings/</c>; adding a language is adding a file (apps/windows/I18N.md).
/// </summary>
public static partial class Loc
{
    /// <summary>The language the app starts in, and the one a missing text falls back to.</summary>
    public const string DefaultLanguage = "th";

    private const string ResourcePrefix = "Mimi.Core.Strings.";

    private static readonly Dictionary<string, LanguageCatalog> Catalogs = Load();

    internal static LanguageCatalog Current { get; private set; } = Catalogs[DefaultLanguage];

    /// <summary>The languages to choose from, the default one first.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages =>
        Catalogs.Values.OrderBy(catalog => catalog.Code != DefaultLanguage).ThenBy(catalog => catalog.Code, StringComparer.Ordinal)
            .Select(catalog => (catalog.Code, catalog.Name)).ToList();

    /// <summary>The code of the language on screen ("th", "en", …).</summary>
    public static string Language => Current.Code;

    /// <summary>True when this language is written right to left: windows, dialogs and menus mirror.</summary>
    public static bool IsRightToLeft => Current.RightToLeft;

    /// <summary>How this language writes dates.</summary>
    public static CultureInfo Culture => new(Current.Culture);

    public static event Action? Changed;

    /// <summary>Chooses a language; one there is no catalog for means the default.</summary>
    public static void Set(string? code)
    {
        var next = code is not null && Catalogs.TryGetValue(code, out var found) ? found : Catalogs[DefaultLanguage];
        if (ReferenceEquals(next, Current)) return;
        Current = next;
        Changed?.Invoke();
    }

    /// <summary>
    /// Marks a key that is looked up later (<c>T(variable)</c>), such as one kept in a table. The catalog test
    /// counts it as a use and fails when the key does not exist.
    /// </summary>
    public static TextKey Key(string key) => new(key);

    /// <summary>The text of a key kept for later, in the language chosen when it is shown.</summary>
    public static string T(TextKey key) => T(key.Name);

    /// <summary>The text of a key in the chosen language.</summary>
    public static string T(string key) =>
        Current.Texts.TryGetValue(key, out var text) ? text
        : Catalogs[DefaultLanguage].Texts.TryGetValue(key, out var fallback) ? fallback
        : key;

    /// <summary>
    /// The text with its <c>{name}</c> placeholders filled: <c>Loc.T("chat.reply_to", ("who", who))</c>. The names
    /// let every language put them in its own order. <c>{{…}}</c> is not a placeholder: it stays as written.
    /// </summary>
    public static string T(string key, params (string Name, object? Value)[] args) =>
        Placeholder().Replace(T(key), match =>
        {
            foreach (var (name, value) in args)
            {
                if (name == match.Groups[1].Value) return value?.ToString() ?? "";
            }
            return match.Value;
        });

    /// <summary>The names of a text's placeholders (what <see cref="T(string, ValueTuple{string, object}[])"/> fills).</summary>
    internal static IEnumerable<string> PlaceholdersOf(string text) => Placeholder().Matches(text).Select(match => match.Groups[1].Value);

    [GeneratedRegex(@"(?<!\{)\{([A-Za-z_][A-Za-z0-9_]*)\}(?!\})")]
    private static partial Regex Placeholder();

    /// <summary>For tests: a language that is not shipped, until the result is disposed.</summary>
    internal static IDisposable Add(LanguageCatalog catalog)
    {
        Catalogs.Add(catalog.Code, catalog);
        return new Removal(catalog.Code);
    }

    private sealed class Removal(string code) : IDisposable
    {
        public void Dispose()
        {
            if (Current.Code == code) Set(DefaultLanguage);
            Catalogs.Remove(code);
        }
    }

    private static Dictionary<string, LanguageCatalog> Load()
    {
        var assembly = typeof(Loc).Assembly;
        var catalogs = new Dictionary<string, LanguageCatalog>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !resource.EndsWith(".json", StringComparison.Ordinal)) continue;
            var code = resource[ResourcePrefix.Length..^".json".Length];
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            catalogs.Add(code, LanguageCatalog.Parse(code, reader.ReadToEnd()));
        }
        return catalogs;
    }
}
