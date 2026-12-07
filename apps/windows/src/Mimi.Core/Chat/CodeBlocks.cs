using System.Text.Json;

namespace Mimi.Core.Chat;

/// <summary>One line of the change a file tool made: the file's name, a line put in, taken out, or left as it was.</summary>
public enum DiffKind { File, Added, Removed, Same }

public sealed record DiffLine(DiffKind Kind, string Text);

/// <summary>
/// The change an editing tool was asked to make, read from what it was given, so a Code session can draw it
/// green and red. <c>edit_file</c> and <c>apply_patch</c> carry both sides; <c>write_file</c> carries only the new
/// content, so all of it reads as added.
/// </summary>
public static class CodeDiff
{
    public const int MaxLines = 600;
    private const int Context = 3;
    private const int MaxCompared = 400;

    public static IReadOnlyList<DiffLine> Of(string tool, JsonElement input)
    {
        var lines = new List<DiffLine>();
        if (input.ValueKind != JsonValueKind.Object) return lines;
        switch (tool)
        {
            case "write_file" when Text(input, "path") is { } path && Text(input, "content") is { } content:
                lines.Add(new DiffLine(DiffKind.File, path));
                lines.AddRange(Split(content).Select(line => new DiffLine(DiffKind.Added, line)));
                break;
            case "edit_file":
                Edit(lines, input);
                break;
            case "apply_patch" when input.TryGetProperty("patches", out var patches) && patches.ValueKind == JsonValueKind.Array:
                foreach (var patch in patches.EnumerateArray()) Edit(lines, patch);
                break;
        }
        if (lines.Count > MaxLines)
        {
            lines.RemoveRange(MaxLines, lines.Count - MaxLines);
            lines.Add(new DiffLine(DiffKind.Same, "…"));
        }
        return lines;
    }

    private static void Edit(List<DiffLine> lines, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object || Text(patch, "path") is not { } path
            || Text(patch, "old_string") is not { } before || Text(patch, "new_string") is not { } after) return;
        lines.Add(new DiffLine(DiffKind.File, path));
        lines.AddRange(Trim(Compare(Split(before), Split(after))));
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[] Split(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>The longest common run of lines stays; the rest is taken out or put in. Very long sides are not compared.</summary>
    private static List<DiffLine> Compare(string[] before, string[] after)
    {
        var result = new List<DiffLine>();
        if (before.Length > MaxCompared || after.Length > MaxCompared)
        {
            result.AddRange(before.Select(line => new DiffLine(DiffKind.Removed, line)));
            result.AddRange(after.Select(line => new DiffLine(DiffKind.Added, line)));
            return result;
        }
        var common = new int[before.Length + 1, after.Length + 1];
        for (var a = before.Length - 1; a >= 0; a--)
        for (var b = after.Length - 1; b >= 0; b--)
            common[a, b] = before[a] == after[b] ? common[a + 1, b + 1] + 1 : Math.Max(common[a + 1, b], common[a, b + 1]);
        int i = 0, j = 0;
        while (i < before.Length || j < after.Length)
        {
            if (i < before.Length && j < after.Length && before[i] == after[j])
            {
                result.Add(new DiffLine(DiffKind.Same, before[i]));
                i++;
                j++;
            }
            else if (i < before.Length && (j == after.Length || common[i + 1, j] >= common[i, j + 1])) result.Add(new DiffLine(DiffKind.Removed, before[i++]));
            else result.Add(new DiffLine(DiffKind.Added, after[j++]));
        }
        return result;
    }

    /// <summary>Unchanged lines far from any change become one "…".</summary>
    private static IEnumerable<DiffLine> Trim(List<DiffLine> lines)
    {
        var skipped = false;
        for (var at = 0; at < lines.Count; at++)
        {
            var near = false;
            for (var other = Math.Max(0, at - Context); other <= Math.Min(lines.Count - 1, at + Context); other++)
                near |= lines[other].Kind != DiffKind.Same;
            if (near)
            {
                skipped = false;
                yield return lines[at];
            }
            else if (!skipped)
            {
                skipped = true;
                yield return new DiffLine(DiffKind.Same, "…");
            }
        }
    }
}

/// <summary>How much of a long block shows before it is opened.</summary>
public static class CodeFold
{
    public const int Lines = 14;
    private const int Characters = 1400;

    /// <summary>The start of <paramref name="text"/>; the same string when nothing had to be left out.</summary>
    public static string Preview(string text)
    {
        var end = 0;
        for (var line = 0; line < Lines; line++)
        {
            var next = text.IndexOf('\n', end);
            if (next < 0)
            {
                end = text.Length;
                break;
            }
            end = next + 1;
        }
        end = Math.Min(end, Characters);
        return end >= text.Length ? text : text[..end].TrimEnd() + "\n…";
    }
}
