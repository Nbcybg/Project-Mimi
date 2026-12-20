namespace Mimi.Core.Chat;

/// <summary>A station of the chat's rail: one line of the conversation to jump to.</summary>
/// <param name="Line">Its place among the lines drawn, top to bottom.</param>
/// <param name="Kind">user | reply | command | notice.</param>
/// <param name="Preview">The first words, for the tooltip.</param>
public sealed record ChatStation(int Line, string Kind, string Preview);

/// <summary>
/// Which lines of a conversation get a station on the rail beside the chat (a subway line of the
/// conversation): what was said and the commands run, so any line can be jumped to.
/// </summary>
public static class ChatStations
{
    public const int PreviewLength = 80;

    /// <summary>The least distance between two dots' centres on the rail.</summary>
    public const double DotGap = 14;

    /// <summary>The rail's margin at the top and the bottom: the first and the last dot hug the edge.</summary>
    public const double RailMargin = 10;

    public static IReadOnlyList<ChatStation> Of(IReadOnlyList<CodeLine> lines)
    {
        var stations = new List<ChatStation>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (kind, text) = lines[i] switch
            {
                CodeLine.User user => ("user", user.Text),
                CodeLine.Reply reply => ("reply", reply.Text),
                CodeLine.Command command => ("command", command.Line),
                CodeLine.Notice notice => ("notice", notice.Text),
                _ => ("", ""),
            };
            if (kind.Length > 0) stations.Add(new ChatStation(i, kind, PreviewOf(text)));
        }
        return stations;
    }

    /// <summary>
    /// What the rail draws, as far as its structure goes: the count, the kinds and line numbers of the
    /// stations and the branches (id, title and how many are below each). Not the words of the stations:
    /// an answer growing as it streams keeps the same key, so its dot only needs its name and tooltip updated.
    /// </summary>
    public static string KeyOf(IReadOnlyList<ChatStation> stations, IReadOnlyList<ChatBranch> branches) =>
        string.Join(",", stations.Select(station => $"{station.Line}:{station.Kind}"))
        + "|" + string.Join(",", branches.Select(branch => $"{branch.SessionId}:{branch.Title}:{branch.Below}:{branch.At}"));

    /// <summary>
    /// The drawn dot a branch leaves from, as an index into <paramref name="drawn"/> (-1: the start of
    /// the line, before every dot). <paramref name="users"/> is how many user messages were written when
    /// the fork was made: it leaves after the turn they belong to, at the last station before the next
    /// user station (the last station when none follows). Thinning may have dropped that station: the
    /// nearest drawn one at or before it is used.
    /// </summary>
    public static int LeaveIndex(IReadOnlyList<ChatStation> stations, IReadOnlyList<int> drawn, int users)
    {
        if (users <= 0 || stations.Count == 0 || drawn.Count == 0) return -1;
        var at = stations.Count - 1;
        var seen = 0;
        for (var i = 0; i < stations.Count; i++)
        {
            if (stations[i].Kind != "user") continue;
            if (++seen == users + 1)
            {
                at = i - 1;
                break;
            }
        }
        var nearest = -1;
        for (var d = 0; d < drawn.Count && drawn[d] <= at; d++) nearest = d;
        return nearest;
    }

    /// <summary>
    /// Which stations fit the rail's height with at least <see cref="DotGap"/> between neighbours'
    /// centres, as indices into <paramref name="stations"/> in order. The first and the last always stay;
    /// commands go first, then notices, then replies and user messages, each thinned evenly.
    /// </summary>
    public static IReadOnlyList<int> Choose(IReadOnlyList<ChatStation> stations, double height)
    {
        var all = Enumerable.Range(0, stations.Count).ToList();
        if (stations.Count <= 2) return all;
        // The same span the rail lays its dots over (margin to margin), and how many fit in it.
        var span = double.IsFinite(height) ? Math.Max(0, height - RailMargin * 2) : 0;
        var capacity = Math.Max(2, (int)Math.Min(int.MaxValue - 1, span / DotGap) + 1);
        if (stations.Count <= capacity) return all;
        var keep = Enumerable.Repeat(true, stations.Count).ToArray();
        var over = stations.Count - capacity;
        // Lowest worth first: a command says the least, then a notice, then an answer, then a person's words.
        foreach (var kind in new[] { "command", "notice", "reply", "user" })
        {
            if (over == 0) break;
            var candidates = Enumerable.Range(1, stations.Count - 2).Where(index => keep[index] && stations[index].Kind == kind).ToList();
            if (candidates.Count == 0) continue;
            // Evenly over the whole run: what stays sits at equal steps from the first candidate to the last,
            // so thinning a kind never empties one end of the conversation before touching the other.
            var left = Math.Max(0, candidates.Count - over);
            var chosen = new HashSet<int>();
            if (left == 1) chosen.Add(candidates[(candidates.Count - 1) / 2]);
            else for (var step = 0; step < left; step++) chosen.Add(candidates[(int)Math.Round(step * (candidates.Count - 1.0) / (left - 1))]);
            foreach (var index in candidates)
            {
                if (chosen.Contains(index)) continue;
                keep[index] = false;
                over--;
            }
        }
        return all.Where(index => keep[index]).ToList();
    }

    /// <summary>
    /// The dot where the person is: the last station whose line starts at or above the top of the view
    /// (a little margin above the top counts as reached), or the last one when the view is at its end.
    /// <paramref name="tops"/> are the lines' offsets in the content, in station order.
    /// </summary>
    public static int CurrentIndex(IReadOnlyList<double> tops, double offset, double scrollableHeight, double margin = 12)
    {
        if (tops.Count == 0) return 0;
        if (scrollableHeight > 0 && offset >= scrollableHeight - 0.5) return tops.Count - 1;
        var at = 0;
        for (var i = 0; i < tops.Count && tops[i] <= offset + margin; i++) at = i;
        return at;
    }

    /// <summary>The first words on one line, cut at a word: short enough for a tooltip.</summary>
    public static string PreviewOf(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= PreviewLength) return line;
        var cut = line.LastIndexOf(' ', PreviewLength);
        return (cut > PreviewLength / 2 ? line[..cut] : line[..PreviewLength]).TrimEnd() + "…";
    }
}
