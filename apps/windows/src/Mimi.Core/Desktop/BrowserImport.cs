using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Desktop;

/// <summary>A browser profile found on this computer.</summary>
/// <param name="Name">The browser, and the profile when there are several ("Microsoft Edge · Work").</param>
/// <param name="CanReadCookies">Firefox only. Edge, Chrome and the others lock their cookies to themselves, against programs that steal them; that lock is left alone.</param>
public sealed record BrowserSource(string Id, string Name, string Folder, bool CanReadCookies);

/// <summary>One cookie to put in the Workspace browser. <paramref name="Expires"/> is in seconds since 1970, 0 = until the browser closes.</summary>
public sealed record ImportedCookie(string Host, string Path, string Name, string Value, long Expires, bool Secure, bool HttpOnly, string SameSite)
{
    /// <summary>Never the value: whoever has it is signed in.</summary>
    public override string ToString() => $"{Name} of {Host}";
}

/// <summary>One page of a history.</summary>
public sealed record VisitedPage(string Url, string Title, int Visits, long LastVisit);

/// <summary>
/// What the Workspace browser can take over from the browsers of this computer: which there are, their history, and Firefox's cookies
/// (or a cookie file the person exported). Nothing is read before the person picked it, and nothing leaves the computer. Saved
/// passwords are not read at all.
/// </summary>
public static class BrowserImport
{
    public const int MaxPages = 3000;

    /// <summary>Chromium's clock starts in 1601.</summary>
    private const long ChromiumEpochSeconds = 11_644_473_600;

    private static readonly (string Id, string Name, bool Roaming, string[] Folder, bool Profiles)[] Chromium =
    [
        ("edge", "Microsoft Edge", false, ["Microsoft", "Edge", "User Data"], true),
        ("chrome", "Google Chrome", false, ["Google", "Chrome", "User Data"], true),
        ("brave", "Brave", false, ["BraveSoftware", "Brave-Browser", "User Data"], true),
        ("vivaldi", "Vivaldi", false, ["Vivaldi", "User Data"], true),
        ("opera", "Opera", true, ["Opera Software", "Opera Stable"], false),
        ("operagx", "Opera GX", true, ["Opera Software", "Opera GX Stable"], false),
    ];

    /// <summary>This account's two data folders, or those of <c>MIMI_WINDOWS_HOME</c> (a test must not see the person's real browsers).</summary>
    public static (string Local, string Roaming) Roots() =>
        Environment.GetEnvironmentVariable("MIMI_WINDOWS_HOME") is { Length: > 0 } home
            ? (Path.Combine(home, "Local"), Path.Combine(home, "Roaming"))
            : (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    // ---------- what there is ----------

    /// <summary>The browsers with something to import, by their folders only: no history or cookie is opened here.</summary>
    /// <param name="earlier">The Firefox profile that older versions of the Workspace browser used.</param>
    public static IReadOnlyList<BrowserSource> Detect(string local, string roaming, string? earlier = null, string earlierName = "")
    {
        var found = new List<BrowserSource>();
        foreach (var (id, name, isRoaming, folder, profiles) in Chromium)
        {
            var root = Path.Combine([isRoaming ? roaming : local, .. folder]);
            if (!Directory.Exists(root)) continue;
            // Newer Opera versions keep profiles too; older ones keep the files in the folder itself.
            var candidates = Subfolders(root).Where(path => Path.GetFileName(path) is var part && (part == "Default" || part.StartsWith("Profile ", StringComparison.Ordinal))).ToList();
            if (!profiles && File.Exists(Path.Combine(root, "History"))) candidates.Insert(0, root);
            candidates.RemoveAll(path => !File.Exists(Path.Combine(path, "History")));
            var names = ProfileNames(Path.Combine(root, "Local State"));
            foreach (var path in candidates)
            {
                var part = Path.GetFileName(path);
                found.Add(new BrowserSource($"{id}:{part}", candidates.Count == 1 ? name : $"{name} · {names.GetValueOrDefault(part, part)}", path, false));
            }
        }
        var firefoxes = Subfolders(Path.Combine(roaming, "Mozilla", "Firefox", "Profiles")).Where(path => File.Exists(Path.Combine(path, "places.sqlite"))).ToList();
        foreach (var path in firefoxes)
        {
            var part = Path.GetFileName(path);
            // "x1y2z3.default-release": the random part says nothing to a person.
            found.Add(new BrowserSource($"firefox:{part}", firefoxes.Count == 1 ? "Mozilla Firefox" : $"Mozilla Firefox · {part[(part.IndexOf('.') + 1)..]}", path, true));
        }
        if (earlier is not null && File.Exists(Path.Combine(earlier, "cookies.sqlite"))) found.Add(new BrowserSource("mimi-firefox", earlierName, earlier, true));
        return found;
    }

    private static IEnumerable<string> Subfolders(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase) : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The names a person gave the profiles; a file that does not say gives none.</summary>
    private static Dictionary<string, string> ProfileNames(string localState)
    {
        try
        {
            var profiles = JsonNode.Parse(File.ReadAllText(localState))?["profile"]?["info_cache"] as JsonObject;
            return profiles?.Where(entry => entry.Value?["name"] is JsonValue).ToDictionary(entry => entry.Key, entry => entry.Value!["name"]!.ToString()) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    // ---------- history ----------

    /// <summary>The newest web pages of a source.</summary>
    /// <exception cref="IOException">The browser's file could not be read.</exception>
    public static IReadOnlyList<VisitedPage> History(BrowserSource source)
    {
        var firefox = source.CanReadCookies;
        var rows = firefox
            ? SqliteFile.Query(Path.Combine(source.Folder, "places.sqlite"), $"SELECT url, title, visit_count, last_visit_date / 1000000 FROM moz_places WHERE hidden = 0 AND visit_count > 0 AND url LIKE 'http%' ORDER BY last_visit_date DESC LIMIT {MaxPages}")
            : SqliteFile.Query(Path.Combine(source.Folder, "History"), $"SELECT url, title, visit_count, last_visit_time / 1000000 - {ChromiumEpochSeconds} FROM urls WHERE hidden = 0 AND url LIKE 'http%' ORDER BY last_visit_time DESC LIMIT {MaxPages}");
        return rows.Select(row => new VisitedPage(row[0], row[1], (int)Math.Min(int.MaxValue, Number(row[2])), Number(row[3]))).ToList();
    }

    private static long Number(string text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    // ---------- cookies ----------

    /// <summary>The cookies of a Firefox profile that are still good, without those of its container tabs and private windows.</summary>
    /// <exception cref="IOException">The file could not be read.</exception>
    public static IReadOnlyList<ImportedCookie> FirefoxCookies(BrowserSource source, DateTimeOffset now)
    {
        if (!source.CanReadCookies) throw new IOException($"{source.Name} keeps its cookies to itself");
        return SqliteFile.Query(Path.Combine(source.Folder, "cookies.sqlite"), "SELECT host, path, name, value, expiry, isSecure, isHttpOnly, sameSite FROM moz_cookies WHERE originAttributes = ''")
            .Select(row => new ImportedCookie(row[0], row[1], row[2], row[3], Seconds(Number(row[4])), row[5] == "1", row[6] == "1", row[7] switch { "2" => "strict", "0" => "none", _ => "lax" }))
            .Where(cookie => Usable(cookie, now))
            .ToList();
    }

    /// <summary>Newer Firefox versions write the end in milliseconds, older ones in seconds.</summary>
    private static long Seconds(long expiry) => expiry > 100_000_000_000 ? expiry / 1000 : expiry;

    private static bool Usable(ImportedCookie cookie, DateTimeOffset now) =>
        cookie.Host.Trim('.').Length > 0 && cookie.Name.Length > 0 && (cookie.Expires == 0 || cookie.Expires > now.ToUnixTimeSeconds());

    /// <summary>A cookie file exported by the person: Netscape's cookies.txt, or the JSON list that cookie extensions write.</summary>
    /// <exception cref="FormatException">It is neither.</exception>
    public static IReadOnlyList<ImportedCookie> CookieFile(string text, DateTimeOffset now)
    {
        text = text.TrimStart('\uFEFF').Trim();
        var cookies = text.StartsWith('[') || text.StartsWith('{') ? JsonCookies(text) : NetscapeCookies(text);
        if (cookies.Count == 0) throw new FormatException("no cookies in this file");
        return cookies.Where(cookie => Usable(cookie, now)).ToList();
    }

    private static List<ImportedCookie> NetscapeCookies(string text)
    {
        const string httpOnly = "#HttpOnly_";
        var cookies = new List<ImportedCookie>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var hidden = line.StartsWith(httpOnly, StringComparison.Ordinal);
            if (hidden) line = line[httpOnly.Length..];
            else if (line.StartsWith('#')) continue;
            // host, whether it holds for subdomains, path, secure, end, name, value
            var part = line.Split('\t');
            if (part.Length < 7) continue;
            var host = part[1] == "TRUE" && !part[0].StartsWith('.') ? "." + part[0] : part[0];
            cookies.Add(new ImportedCookie(host, part[2], part[5], part[6], Number(part[4]), part[3] == "TRUE", hidden, "lax"));
        }
        return cookies;
    }

    private static List<ImportedCookie> JsonCookies(string text)
    {
        try
        {
            var root = JsonNode.Parse(text);
            var list = root as JsonArray ?? root?["cookies"] as JsonArray ?? [];
            return list.OfType<JsonObject>().Select(entry => new ImportedCookie(
                Text(entry, "domain"), Text(entry, "path") is { Length: > 0 } path ? path : "/", Text(entry, "name"), Text(entry, "value"),
                double.TryParse(Text(entry, "expirationDate") is { Length: > 0 } end ? end : Text(entry, "expires"), NumberStyles.Float, CultureInfo.InvariantCulture, out var expires) && expires > 0 ? (long)expires : 0,
                Text(entry, "secure") == "true", Text(entry, "httpOnly") == "true",
                Text(entry, "sameSite").ToLowerInvariant() switch { "strict" => "strict", "none" or "no_restriction" => "none", _ => "lax" })).ToList();
        }
        catch (JsonException error)
        {
            throw new FormatException(error.Message, error);
        }
    }

    private static string Text(JsonObject entry, string name) => entry[name]?.ToString() ?? "";

    /// <summary>
    /// The site a host belongs to, as a person would name it: "accounts.shop.co.th" is "shop.co.th". A guess without the public suffix
    /// list: a two letter country after a short word ("co.th", "com.au") counts as one ending.
    /// </summary>
    public static string Site(string host)
    {
        var part = host.Trim('.').ToLowerInvariant().Split('.');
        if (part.Length <= 2 || part.All(piece => piece.All(char.IsAsciiDigit))) return string.Join('.', part);
        var keep = part[^1].Length == 2 && part[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', part[^keep..]);
    }
}
