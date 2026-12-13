namespace Mimi.Core.Desktop;

/// <summary>
/// Files dropped on a folder of the Workspace are copied into it. Nothing already there is ever written over:
/// a name that is taken gets " (2)", " (3)", … before its extension.
/// </summary>
public static class FileDrop
{
    /// <summary>A path in <paramref name="folder"/> for <paramref name="name"/> that nothing has yet.
    /// A folder's dot is part of its name ("v1.2 (2)"), so only a file is split at its extension.</summary>
    public static string FreeName(string folder, string name, bool isDirectory = false)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var extension = isDirectory ? "" : Path.GetExtension(name);
        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0)
        {
            stem = name; // ".env" has no stem of its own
            extension = "";
        }
        for (var number = 2; ; number++)
        {
            path = Path.Combine(folder, $"{stem} ({number}){extension}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    /// <summary>
    /// Copies a file or a folder into <paramref name="folder"/> and returns where it went. A link inside a copied
    /// folder is not followed. Copying a folder into itself is refused.
    /// </summary>
    public static string CopyInto(string source, string folder)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Directory.Exists(source))
        {
            if (string.Equals(source, folder, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(Loc.T("workspace.drop_into_itself"));
            }
            var target = FreeName(folder, Path.GetFileName(source), isDirectory: true);
            CopyFolder(new DirectoryInfo(source), target);
            return target;
        }
        var to = FreeName(folder, Path.GetFileName(source));
        File.Copy(source, to);
        return to;
    }

    private static void CopyFolder(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles())
        {
            if (file.LinkTarget is not null) continue; // a link is not followed, file or folder
            file.CopyTo(Path.Combine(to, file.Name));
        }
        foreach (var child in from.EnumerateDirectories())
        {
            if (child.LinkTarget is null) CopyFolder(child, Path.Combine(to, child.Name));
        }
    }
}
