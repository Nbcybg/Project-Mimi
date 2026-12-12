namespace Mimi.Core.Desktop;

/// <summary>One changed file: a one-letter state (A added, M modified, D deleted, R renamed, U not tracked yet) and its path with "/" separators.</summary>
public sealed record ChangedFile(string State, string Path);

/// <summary>One row of the changes list: a folder (with the depth it is shown at) or a file.</summary>
public sealed record ChangeRow(int Depth, string Name, ChangedFile? File);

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
}
