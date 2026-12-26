using System.Text.Json;

namespace Mimi.Core.Desktop;

/// <summary>
/// The pages the Workspace browser knows: visited here, or imported. They are offered while an address is typed. Kept in one file on
/// this computer per account, never sent anywhere.
/// </summary>
public sealed class BrowserHistory
{
    private readonly string file;
    private readonly Dictionary<string, VisitedPage> pages = new(StringComparer.Ordinal);
    private bool changed;

    public BrowserHistory(string file)
    {
        this.file = file;
        try
        {
            if (File.Exists(file)) Add(JsonSerializer.Deserialize<List<VisitedPage>>(File.ReadAllText(file)) ?? []);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // an unreadable list starts empty
        }
        changed = false;
    }

    public int Count => pages.Count;

    /// <summary>A page was opened here.</summary>
    public void Visit(string url, string title, DateTimeOffset now)
    {
        if (!Web(url)) return;
        pages[url] = new VisitedPage(url, title, (pages.GetValueOrDefault(url)?.Visits ?? 0) + 1, now.ToUnixTimeSeconds());
        changed = true;
    }

    /// <summary>Takes pages over from another browser; importing the same ones again changes nothing. Returns how many were new.</summary>
    public int Add(IEnumerable<VisitedPage> more)
    {
        var before = pages.Count;
        foreach (var page in more)
        {
            if (page.Url is null || !Web(page.Url)) continue;
            var known = pages.GetValueOrDefault(page.Url);
            if (known is not null && known.LastVisit >= page.LastVisit && known.Visits >= page.Visits) continue;
            pages[page.Url] = page with { Title = page.Title ?? "", Visits = Math.Max(page.Visits, known?.Visits ?? 0), LastVisit = Math.Max(page.LastVisit, known?.LastVisit ?? 0) };
            changed = true;
        }
        return pages.Count - before;
    }

    private static bool Web(string url) => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pages whose address or title has every typed word; an address that starts with it comes first, then the ones opened most.</summary>
    public IReadOnlyList<VisitedPage> Suggest(string typed, int most = 8)
    {
        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        return pages.Values
            .Where(page => words.All(word => page.Url.Contains(word, StringComparison.OrdinalIgnoreCase) || page.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(page => Bare(page.Url).StartsWith(words[0], StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(page => page.Visits).ThenByDescending(page => page.LastVisit)
            .Take(most).ToList();
    }

    private static string Bare(string url)
    {
        var bare = url[(url.IndexOf("//", StringComparison.Ordinal) + 2)..];
        return bare.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? bare[4..] : bare;
    }

    /// <summary>Writes the newest pages when something changed.</summary>
    public void Save()
    {
        if (!changed) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(pages.Values.OrderByDescending(page => page.LastVisit).Take(BrowserImport.MaxPages)));
            changed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // kept in memory; the next save tries again
        }
    }

    public void Clear()
    {
        pages.Clear();
        changed = false;
        File.Delete(file);
    }
}
