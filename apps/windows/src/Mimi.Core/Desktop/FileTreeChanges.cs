namespace Mimi.Core.Desktop;

/// <summary>One child of a folder: its name and whether it is a folder.</summary>
public readonly record struct TreeChild(string Name, bool Dir);

/// <summary>One step of a folder update: a child and the index it is taken from or put at.</summary>
public readonly record struct TreeStep(int Index, TreeChild Child);

/// <summary>
/// What one folder's listing changed by: the children to take out (highest index first, so each index stays
/// valid as they go) and the children to put in (lowest first, each at the index it ends up at).
/// </summary>
public sealed record TreeDiff(IReadOnlyList<TreeStep> Removals, IReadOnlyList<TreeStep> Inserts);

/// <summary>
/// The part of the Files tab following the disk that needs no window: how a folder's children differ from
/// what the tree shows, and which paths a watcher leaves alone. <see cref="Diff"/> puts the new children in
/// the tree's order (folders first, then by name), so a caller only removes and inserts at the given indexes.
/// </summary>
public static class FileTreeChanges
{
    /// <summary>Folders whose churn is not the person's work: a package folder and git's own store.</summary>
    private static readonly string[] IgnoredNames = [".git", "node_modules"];

    /// <param name="old">The children the tree shows, in their order.</param>
    /// <param name="now">The children on disk, in any order.</param>
    public static TreeDiff Diff(IReadOnlyList<TreeChild> old, IEnumerable<TreeChild> now)
    {
        var sorted = now.OrderBy(child => child.Dir ? 0 : 1).ThenBy(child => child.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var wanted = sorted.ToHashSet();
        // A child is the same only with the same name and kind: a file replaced by a folder of its name goes and comes back.
        var removals = new List<TreeStep>();
        for (var index = old.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(old[index])) removals.Add(new TreeStep(index, old[index]));
        }
        var had = old.ToHashSet();
        var inserts = new List<TreeStep>();
        for (var index = 0; index < sorted.Count; index++)
        {
            if (!had.Contains(sorted[index])) inserts.Add(new TreeStep(index, sorted[index]));
        }
        return new TreeDiff(removals, inserts);
    }

    /// <summary>A path at or inside a .git or node_modules folder; whole folder names only ("my_node_modules" is kept).</summary>
    public static bool Ignored(string path) =>
        path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => IgnoredNames.Contains(part, StringComparer.OrdinalIgnoreCase));
}
