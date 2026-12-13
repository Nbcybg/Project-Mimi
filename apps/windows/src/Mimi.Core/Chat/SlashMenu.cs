using System.Text.RegularExpressions;

namespace Mimi.Core.Chat;

public enum SlashKind { Command, Skill, File }

/// <summary>
/// One line of the list that opens over a composer: a command of the app, a skill, or (after "@") a file.
/// <paramref name="Ready"/> false = it exists but is not switched on here; <paramref name="State"/> says why.
/// </summary>
public sealed record SlashItem(SlashKind Kind, string Name, string Description, bool Ready = true, string State = "");

public static partial class SlashMenu
{
    /// <summary>The most lines the list shows at once.</summary>
    public const int Most = 40;

    /// <summary>
    /// What fits the letters typed: names that start with them first, then names or descriptions that contain them.
    /// Within each, what is ready comes before what is not; the given order is otherwise kept.
    /// </summary>
    public static IReadOnlyList<SlashItem> Filter(IEnumerable<SlashItem> items, string typed)
    {
        var all = items.ToList();
        var starts = all.Where(item => item.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        var holds = typed.Length == 0
            ? []
            : all.Where(item => !item.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                && (item.Name.Contains(typed, StringComparison.OrdinalIgnoreCase) || item.Description.Contains(typed, StringComparison.OrdinalIgnoreCase)));
        return starts.OrderBy(item => item.Kind).ThenBy(item => item.Ready ? 0 : 1)
            .Concat(holds.OrderBy(item => item.Kind).ThenBy(item => item.Ready ? 0 : 1))
            .Take(Most).ToList();
    }

    [GeneratedRegex(@"(^|\s|\p{IsThai})@([^\s@""]*)$")]
    private static partial Regex FileTypingPattern();

    /// <summary>The "@path" being typed at the caret: where the text after @ starts and what is there; null when the caret is not in one.</summary>
    public static (int Start, string Typed)? FileTyping(string text, int caret)
    {
        if (caret < 0 || caret > text.Length) return null;
        var match = FileTypingPattern().Match(text[..caret]);
        if (!match.Success) return null;
        var typed = match.Groups[2].Value;
        return (caret - typed.Length, typed);
    }

    /// <summary>The files that fit, the ones whose own name starts with what was typed first; paths use "/".</summary>
    public static IReadOnlyList<SlashItem> Files(IEnumerable<string> paths, string typed)
    {
        var wanted = typed.Replace('\\', '/');
        return paths.Select(path => path.Replace('\\', '/'))
            .Where(path => path.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path[(path.LastIndexOf('/') + 1)..].StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => path.Length)
            .Take(Most)
            .Select(path => new SlashItem(SlashKind.File, path, ""))
            .ToList();
    }
}
