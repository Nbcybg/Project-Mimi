using System.IO.Enumeration;

namespace Mimi.Core.Chat;

/// <summary>
/// Which files of a chosen folder are attached (the web's "add folder"): the visible ones, subfolders included,
/// at most as many as one message still takes. Names starting with a dot stay out — .env and .git live there.
/// </summary>
public static class FolderFiles
{
    /// <summary>The most files one message carries (the core's MAX_CHAT_ATTACHMENTS).</summary>
    public const int PerMessage = 20;

    /// <summary>
    /// The files below <paramref name="root"/>, as paths from it. Hidden and system entries stay out, and a link to
    /// another folder is not followed (a OneDrive folder is a reparse point too, but no link: it is read).
    /// </summary>
    public static List<string> Under(string root, int most = 5000)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var found = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !(entry.FileName is ['.', ..]) && ((entry.Attributes & FileAttributes.ReparsePoint) == 0 || new DirectoryInfo(entry.ToFullPath()).LinkTarget is null),
        };
        return found.Take(most).Select(path => Path.GetRelativePath(root, path)).ToList();
    }

    /// <param name="relative">Paths below the chosen folder.</param>
    public static (IReadOnlyList<string> Take, bool More) Pick(IEnumerable<string> relative, int alreadyStaged)
    {
        var room = Math.Max(0, PerMessage - alreadyStaged);
        var take = new List<string>();
        foreach (var path in relative)
        {
            if (path.Split('/', '\\').Any(part => part.StartsWith('.'))) continue;
            if (take.Count >= room) return (take, true);
            take.Add(path);
        }
        return (take, false);
    }
}
