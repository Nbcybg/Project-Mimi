using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>How far back a session's last message may be.</summary>
public enum SessionAge { Any, Today, Week, Month }

/// <summary>The quick choices of the list's strip: everything, what is working now, what has not been read, and the archive.</summary>
public enum SessionQuick { All, Working, Unread, Archived }

/// <summary>How the list is grouped: by project folder, by when it was last used, or by what it is doing.</summary>
public enum SessionGrouping { Folder, Time, Status }

public static class SessionChoices
{
    public static string Id(SessionGrouping grouping) => grouping switch { SessionGrouping.Time => "time", SessionGrouping.Status => "status", _ => "folder" };

    public static SessionGrouping Grouping(string? id) => id switch { "time" => SessionGrouping.Time, "status" => SessionGrouping.Status, _ => SessionGrouping.Folder };

    public static string Id(SessionQuick quick) => quick switch { SessionQuick.Working => "working", SessionQuick.Unread => "unread", SessionQuick.Archived => "archived", _ => "all" };

    public static SessionQuick Quick(string? id) => id switch { "working" => SessionQuick.Working, "unread" => SessionQuick.Unread, "archived" => SessionQuick.Archived, _ => SessionQuick.All };
}

/// <summary>
/// What the session list shows. Every condition that is set must hold at once: the words (in the title or folder), the
/// archive, only unread or only working ones, one folder, one mode, one model, and how recent.
/// </summary>
public sealed record CodeSessionFilter(
    string Text = "",
    bool Archived = false,
    bool UnreadOnly = false,
    string? Folder = null,
    string? Mode = null,
    bool RunningOnly = false,
    string? Model = null,
    SessionAge Within = SessionAge.Any)
{
    public bool IsDefault => Text.Trim().Length == 0 && !Archived && !UnreadOnly && Folder is null && Mode is null && !RunningOnly && Model is null && Within == SessionAge.Any;

    /// <summary>The conditions beyond the words and the quick choice (the ones the filter popup holds).</summary>
    public bool HasDetails => Folder is not null || Mode is not null || Model is not null || Within != SessionAge.Any;

    public SessionQuick Quick => Archived ? SessionQuick.Archived : RunningOnly ? SessionQuick.Working : UnreadOnly ? SessionQuick.Unread : SessionQuick.All;

    /// <summary>The quick choice replaces the other quick choices; everything else stays.</summary>
    public CodeSessionFilter With(SessionQuick quick) => this with
    {
        Archived = quick == SessionQuick.Archived,
        RunningOnly = quick == SessionQuick.Working,
        UnreadOnly = quick == SessionQuick.Unread,
    };

    /// <summary>Nothing but the words and the quick choice stay: the "clear the filters" button.</summary>
    public CodeSessionFilter ClearDetails() => this with { Folder = null, Mode = null, Model = null, Within = SessionAge.Any };
}

/// <summary>One line of the list: a heading (<see cref="Header"/>) or a session at some depth of nesting.</summary>
public sealed record CodeSessionRow(CodeSessionView? Session, string? Header, string? Folder, int Depth)
{
    /// <summary>A heading's name in the saved list of folded groups.</summary>
    public string Key { get; init; } = "";

    /// <summary>Set on the heading of one of the user's own sections.</summary>
    public string? Section { get; init; }

    /// <summary>A folded heading, and the most urgent of what it hides (waiting, then working, then unread).</summary>
    public bool Collapsed { get; init; }

    public CodeSessionView? Signal { get; init; }

    /// <summary>A session with others nested under it in this list: it folds like a heading.</summary>
    public bool HasChildren { get; init; }

    public bool IsHeader => Header is not null;
}

/// <summary>
/// Turns the sessions into the lines of the list: filtered, then the user's own sections (by name) and the project
/// folders of the rest (the newest first), pinned sessions on top of their group, then the newest. A session nested
/// under another sits below it.
/// </summary>
public static class CodeSessionRows
{
    public static IReadOnlyList<CodeSessionRow> Build(IEnumerable<CodeSessionView> sessions, CodeSessionFilter? filter = null, SessionGrouping grouping = SessionGrouping.Folder, DateTimeOffset? now = null)
    {
        filter ??= new CodeSessionFilter();
        var at = now ?? DateTimeOffset.Now;
        var shown = sessions.Where(session => Matches(session, filter, at)).ToList();
        return grouping switch
        {
            SessionGrouping.Time => ByBucket(shown, session => TimeBucket(session, at), ["today", "yesterday", "week", "older"]),
            SessionGrouping.Status => ByBucket(shown, StatusBucket, ["waiting", "working", "unread", "done"]),
            _ => ByFolder(shown),
        };
    }

    private static IReadOnlyList<CodeSessionRow> ByFolder(List<CodeSessionView> shown)
    {
        var rows = new List<CodeSessionRow>();
        foreach (var section in Sections(shown))
        {
            rows.Add(new CodeSessionRow(null, section, null, 0) { Key = SectionKey(section), Section = section });
            AddGroup(rows, shown.Where(session => session.Section == section).ToList(), null);
        }

        var groups = shown
            .Where(session => session.Section.Length == 0)
            .GroupBy(session => FolderKey(session.Folder), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Max(session => session.LastMessageAt), StringComparer.Ordinal)
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var names = Headings(groups.Select(group => group.First().Folder).ToList());
        for (var at = 0; at < groups.Count; at++)
        {
            var members = groups[at].ToList();
            var folder = members[0].Folder;
            rows.Add(new CodeSessionRow(null, names[at], folder, 0) { Key = "folder:" + groups[at].Key.ToLowerInvariant() });
            AddGroup(rows, members, folder);
        }
        return rows;
    }

    /// <summary>The names of the user's sections among these sessions, in order.</summary>
    public static IReadOnlyList<string> Sections(IEnumerable<CodeSessionView> sessions) =>
        sessions.Select(session => session.Section).Where(section => section.Length > 0).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public static string SectionKey(string section) => "section:" + section;

    /// <summary>The name of a session in the saved list of folded groups.</summary>
    public static string NodeKey(long id) => "node:" + id;

    /// <summary>
    /// Leaves out what is under a folded heading, or under a folded session. What hides it then carries the most
    /// urgent of what it hides.
    /// </summary>
    public static IReadOnlyList<CodeSessionRow> Fold(IReadOnlyList<CodeSessionRow> rows, IReadOnlyCollection<string> folded)
    {
        var result = new List<CodeSessionRow>();
        // The line that hides what follows it, and how deep a line must be to be hidden (-1: everything up to the next heading).
        var hiding = -1;
        var below = -1;
        var urgency = 0;
        foreach (var row in rows)
        {
            if (!row.IsHeader && hiding >= 0 && row.Depth > below)
            {
                var session = row.Session!;
                var rank = session.Waiting ? 3 : session.Running ? 2 : session.Unread ? 1 : 0;
                if (rank <= urgency) continue;
                urgency = rank;
                result[hiding] = result[hiding] with { Signal = session };
                continue;
            }
            var closed = (row.IsHeader || row.HasChildren) && folded.Contains(row.Key);
            result.Add(row with { Collapsed = closed });
            hiding = closed ? result.Count - 1 : -1;
            below = row.IsHeader ? -1 : row.Depth;
            urgency = 0;
        }
        return result;
    }

    /// <summary>Groups in a fixed order (not by newest), each with a heading even when it is the only one; empty groups are left out.</summary>
    private static IReadOnlyList<CodeSessionRow> ByBucket(List<CodeSessionView> shown, Func<CodeSessionView, string> bucket, string[] order)
    {
        var rows = new List<CodeSessionRow>();
        foreach (var key in order)
        {
            var members = shown.Where(session => bucket(session) == key).ToList();
            if (members.Count == 0) continue;
            rows.Add(new CodeSessionRow(null, GroupHeading(key), null, 0) { Key = "group:" + key });
            AddGroup(rows, members, null);
        }
        return rows;
    }

    private static void AddGroup(List<CodeSessionRow> rows, List<CodeSessionView> members, string? folder)
    {
        // Sessions whose parent is not in this group (or not shown) stand at the top of it.
        var inGroup = members.Select(session => session.Id).ToHashSet();
        var children = members.Where(session => session.ParentId is { } parent && inGroup.Contains(parent)).ToLookup(session => session.ParentId!.Value);
        foreach (var top in Order(members.Where(session => session.ParentId is not { } parent || !inGroup.Contains(parent))))
            Add(rows, top, children, 0, folder ?? top.Folder, []);
    }

    private static string GroupHeading(string key) => key switch
    {
        "today" => Loc.T("workspace.group_today"),
        "yesterday" => Loc.T("workspace.group_yesterday"),
        "week" => Loc.T("workspace.group_week"),
        "older" => Loc.T("workspace.group_older"),
        "waiting" => Loc.T("workspace.group_waiting"),
        "working" => Loc.T("workspace.group_working"),
        "unread" => Loc.T("workspace.group_unread"),
        _ => Loc.T("workspace.group_done"),
    };

    /// <summary>Which day-group a session belongs to, by the day of its last message in the clock of <paramref name="now"/>.</summary>
    public static string TimeBucket(CodeSessionView session, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParse(session.LastMessageAt, out var last)) return "older";
        var days = (now.Date - last.ToOffset(now.Offset).Date).Days;
        return days <= 0 ? "today" : days == 1 ? "yesterday" : days <= 7 ? "week" : "older";
    }

    public static string StatusBucket(CodeSessionView session) => session.Waiting ? "waiting" : session.Running ? "working" : session.Unread ? "unread" : "done";

    /// <summary>How long ago, short: "now", "5 min", "3 h", "2 d", then the date.</summary>
    public static string Age(string iso, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParse(iso, out var at)) return "";
        var span = now - at;
        if (span < TimeSpan.FromMinutes(1)) return Loc.T("workspace.age_now");
        if (span < TimeSpan.FromHours(1)) return Loc.T("workspace.age_minutes", ("n", (int)span.TotalMinutes));
        if (span < TimeSpan.FromDays(1)) return Loc.T("workspace.age_hours", ("n", (int)span.TotalHours));
        if (span < TimeSpan.FromDays(7)) return Loc.T("workspace.age_days", ("n", (int)span.TotalDays));
        return at.ToOffset(now.Offset).ToString("dd/MM/yy", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The folders of these sessions, one entry per folder (written two ways = one), each with a name that tells it apart.</summary>
    public static IReadOnlyList<(string Folder, string Name)> Folders(IEnumerable<CodeSessionView> sessions)
    {
        var distinct = sessions.Select(session => session.Folder).Where(folder => folder.Length > 0)
            .GroupBy(FolderKey, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).OrderBy(FolderKey, StringComparer.OrdinalIgnoreCase).ToList();
        var names = Headings(distinct);
        return distinct.Select((folder, index) => (folder, names[index])).ToList();
    }

    private static void Add(List<CodeSessionRow> rows, CodeSessionView session, ILookup<long, CodeSessionView> children, int depth, string folder, HashSet<long> path)
    {
        // A loop in the data (the core refuses to make one) must not hang the list.
        if (!path.Add(session.Id)) return;
        rows.Add(new CodeSessionRow(session, null, folder, depth) { Key = NodeKey(session.Id), HasChildren = children[session.Id].Any() });
        foreach (var child in Order(children[session.Id])) Add(rows, child, children, depth + 1, folder, path);
        path.Remove(session.Id);
    }

    private static IEnumerable<CodeSessionView> Order(IEnumerable<CodeSessionView> sessions) => sessions
        .OrderByDescending(session => session.Pinned)
        .ThenByDescending(session => session.LastMessageAt, StringComparer.Ordinal)
        .ThenByDescending(session => session.Id);

    public static bool Matches(CodeSessionView session, CodeSessionFilter filter, DateTimeOffset? now = null)
    {
        if (session.Archived != filter.Archived) return false;
        if (filter.UnreadOnly && !session.Unread) return false;
        if (filter.RunningOnly && !session.Running) return false;
        if (filter.Folder is not null && !string.Equals(FolderKey(session.Folder), FolderKey(filter.Folder), StringComparison.OrdinalIgnoreCase)) return false;
        if (filter.Mode is not null && !string.Equals(session.Mode, filter.Mode, StringComparison.Ordinal)) return false;
        if (filter.Model is not null && !string.Equals(session.Model, filter.Model, StringComparison.Ordinal)) return false;
        if (filter.Within != SessionAge.Any)
        {
            var at = now ?? DateTimeOffset.Now;
            var limit = filter.Within switch { SessionAge.Today => 0, SessionAge.Week => 7, _ => 30 };
            if (!DateTimeOffset.TryParse(session.LastMessageAt, out var last) || (at.Date - last.ToOffset(at.Offset).Date).Days > limit) return false;
        }
        // Every word must be somewhere in the title or the folder.
        foreach (var word in filter.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!session.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase) && !session.Folder.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                && !session.Section.Contains(word, StringComparison.CurrentCultureIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>The same folder written two ways (a trailing slash, the other slash) is one group.</summary>
    public static string FolderKey(string folder) => folder.Replace('\\', '/').TrimEnd('/');

    /// <summary>The folder's own name; when two groups would share one, enough of the path above it to tell them apart.</summary>
    private static List<string> Headings(IReadOnlyList<string> folders)
    {
        var parts = folders.Select(folder => FolderKey(folder).Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var result = new List<string>();
        for (var at = 0; at < parts.Count; at++)
        {
            var take = 1;
            // Take one more segment while another group ends with the same ones.
            while (take < parts[at].Length && parts.Where((_, other) => other != at).Any(other => Tail(other, take).Equals(Tail(parts[at], take), StringComparison.OrdinalIgnoreCase))) take++;
            result.Add(parts[at].Length == 0 ? folders[at] : Tail(parts[at], take));
        }
        return result;
    }

    private static string Tail(string[] segments, int take) => string.Join('/', segments.Skip(Math.Max(0, segments.Length - take)));
}
