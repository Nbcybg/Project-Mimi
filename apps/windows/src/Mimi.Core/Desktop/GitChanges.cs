namespace Mimi.Core.Desktop;

/// <summary>One changed file: a one-letter state (A added, M modified, D deleted, R renamed, U not tracked yet) and its path with "/" separators.</summary>
public sealed record ChangedFile(string State, string Path);

/// <summary>One row of the changes list: a folder (with the depth it is shown at) or a file.</summary>
public sealed record ChangeRow(int Depth, string Name, ChangedFile? File);

/// <summary>A file's added and removed line counts; both are null for a binary file.</summary>
public sealed record FileCounts(int? Added, int? Removed);

/// <summary>Turns <c>git status --porcelain</c> into the files-by-folder list the Changes tab shows.</summary>
public static class GitChanges
{
    public static IReadOnlyList<ChangedFile> Parse(string porcelain)
    {
        var files = new List<ChangedFile>();
        foreach (var raw in porcelain.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 4 || line[2] != ' ') continue;
            var (x, y) = (line[0], line[1]);
            var path = line[3..];
            var arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0) path = path[(arrow + 4)..];
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
            var state = x == '?' && y == '?' ? "U" : (y != ' ' ? y : x).ToString();
            files.Add(new ChangedFile(state, path.Replace('\\', '/')));
        }
        return files;
    }

    /// <summary>Folders first at each level, then files, each sorted by name; a folder row precedes what is in it.</summary>
    public static IReadOnlyList<ChangeRow> Rows(IEnumerable<ChangedFile> files)
    {
        var rows = new List<ChangeRow>();
        void Level(IEnumerable<(string[] Parts, ChangedFile File)> items, int depth)
        {
            var list = items.ToList();
            foreach (var folder in list.Where(item => item.Parts.Length > 1).GroupBy(item => item.Parts[0], StringComparer.OrdinalIgnoreCase).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                rows.Add(new ChangeRow(depth, folder.Key, null));
                Level(folder.Select(item => (item.Parts[1..], item.File)), depth + 1);
            }
            foreach (var file in list.Where(item => item.Parts.Length == 1).OrderBy(item => item.Parts[0], StringComparer.OrdinalIgnoreCase))
                rows.Add(new ChangeRow(depth, file.Parts[0], file.File));
        }
        Level(files.Select(file => (file.Path.Split('/', StringSplitOptions.RemoveEmptyEntries), file)).Where(item => item.Item1.Length > 0), 0);
        return rows;
    }

    /// <summary>The added and removed line counts of <c>git diff --numstat</c> (a binary file counts for neither).</summary>
    public static (int Added, int Removed) Totals(string numstat)
    {
        int added = 0, removed = 0;
        foreach (var line in numstat.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 3) continue;
            if (int.TryParse(parts[0], out var plus)) added += plus;
            if (int.TryParse(parts[1], out var minus)) removed += minus;
        }
        return (added, removed);
    }

    /// <summary>
    /// Per file counts of <c>git diff --numstat -z</c>: NUL separated, a rename keyed by its new path,
    /// "/" separators, looked up without case.
    /// </summary>
    public static IReadOnlyDictionary<string, FileCounts> PerFile(string numstatZ)
    {
        var counts = new Dictionary<string, FileCounts>(StringComparer.OrdinalIgnoreCase);
        var parts = numstatZ.Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var fields = parts[i].Split('\t', 3);
            if (fields.Length < 3) continue;
            var path = fields[2];
            // A rename leaves the path empty here and puts the old and the new one after it.
            if (path.Length == 0 && i + 2 < parts.Length)
            {
                path = parts[i + 2];
                i += 2;
            }
            if (path.Length == 0) continue;
            counts[path.Replace('\\', '/')] = new FileCounts(Count(fields[0]), Count(fields[1]));
        }
        return counts;
    }

    /// <summary>A file git does not track yet, counted as git would once added; null when it cannot be read or is over 2 MB.</summary>
    public static FileCounts? NewFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 2_000_000) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0)) return new FileCounts(null, null);
            var lines = bytes.AsSpan().Count((byte)'\n') + (bytes.Length > 0 && bytes[^1] != '\n' ? 1 : 0);
            return new FileCounts(lines, 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A count, or null for "-" (a binary file).</summary>
    private static int? Count(string text) => int.TryParse(text, out var value) ? value : null;
}
