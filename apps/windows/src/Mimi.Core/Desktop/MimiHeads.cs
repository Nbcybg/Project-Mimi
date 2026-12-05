namespace Mimi.Core.Desktop;

/// <summary>
/// Chooses one of Mimi's head pictures for a mood. The pictures are plain files in <c>Assets/MimiHeads</c>
/// (png, webp, jpg): <c>happy.png</c>, <c>happy-2.png</c>, <c>sleepy.png</c> … A file whose name starts with the mood is
/// that mood's face; with none of the mood, any picture will do; with no pictures at all the screen keeps its orb.
/// </summary>
public static class MimiHeads
{
    private static readonly string[] Kinds = [".png", ".webp", ".jpg", ".jpeg"];

    /// <summary>The pictures in a folder, by name; none when the folder is missing or empty.</summary>
    public static IReadOnlyList<string> In(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.EnumerateFiles(folder)
            .Where(file => Kinds.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The picture for this mood, or null when there is no picture at all. <paramref name="seed"/> chooses among several.</summary>
    public static string? Pick(IReadOnlyList<string> files, string mood, int seed)
    {
        if (files.Count == 0) return null;
        var ofMood = files.Where(file => Path.GetFileNameWithoutExtension(file).StartsWith(mood, StringComparison.OrdinalIgnoreCase)).ToList();
        var from = ofMood.Count > 0 ? ofMood : files;
        return from[Math.Abs(seed % from.Count)];
    }
}
