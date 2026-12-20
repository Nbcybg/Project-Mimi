using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>The counts the Usage tab's turn card shows, from the session's newest turn.</summary>
public sealed record CodeTurnStats(int Edits, int Errors, long Tokens, double CostUsd, int UnknownCalls = 0)
{
    /// <summary>
    /// The newest turn's counts, or null when the usage has no turn or it is not the turn on screen:
    /// <paramref name="newestUserAt"/> is the time of the conversation's newest user message.
    /// </summary>
    public static CodeTurnStats? ForTurn(CodeUsageView usage, string? newestUserAt)
    {
        if (usage.Turn is not { } turn || !SameMoment(turn.StartedAt, newestUserAt)) return null;
        return new CodeTurnStats(turn.Edits, turn.Errors, turn.Tokens, turn.CostUsd, turn.UnknownCalls);
    }

    /// <summary>
    /// The time of the newest user message the conversation shows: the stored ones and what was just
    /// sent but is not in the log yet (so a turn that has not started yet is never taken for the last one).
    /// </summary>
    public static string? NewestUserAt(CodeTimeline? timeline)
    {
        if (timeline is null) return null;
        var times = timeline.MessageList.Where(message => message.Role == "user").Select(message => message.CreatedAt)
            .Concat(timeline.PendingList.Select(message => message.CreatedAt))
            .Where(iso => iso is { Length: > 0 })
            .Select(iso => (Iso: iso!, At: DateTimeOffset.TryParse(iso, out var at) ? at : (DateTimeOffset?)null))
            .ToList();
        if (times.Count == 0) return null;
        var newest = times.Where(entry => entry.At is not null).OrderBy(entry => entry.At).LastOrDefault();
        return newest.Iso ?? times[^1].Iso;
    }

    /// <summary>Two ISO times that mean the same moment (the same instant may be written with another offset or precision).</summary>
    public static bool SameMoment(string? a, string? b) =>
        DateTimeOffset.TryParse(a, out var first) && DateTimeOffset.TryParse(b, out var second)
            ? first == second
            : a is { Length: > 0 } && string.Equals(a, b, StringComparison.Ordinal);
}

/// <summary>A running turn's clock, as a short fixed-width time.</summary>
public static class TurnClock
{
    /// <summary>04:12 under an hour, 1:04:12 from there (hours, minutes, seconds).</summary>
    public static string Format(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";
    }
}
