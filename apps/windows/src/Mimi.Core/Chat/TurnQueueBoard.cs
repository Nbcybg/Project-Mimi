using System.Text.Json;
using Mimi.Core.Hub;

namespace Mimi.Core.Chat;

/// <summary>One row of the core's turn queue (<c>QueuedTurnView</c>).</summary>
/// <param name="Sent">The message already shows in the chat: resuming sends it a second time.</param>
public sealed record QueuedMessage(long Id, long ChatId, string Status, string Text, int Attachments, bool Sent, string? ClientId, long? SessionId = null)
{
    /// <summary>Waits for the person: paused by them, or left over when the server stopped.</summary>
    public bool Stopped => Status is "paused" or "held" or "interrupted";

    public string StatusLabel => Status switch
    {
        "running" => Loc.T("chat.answering"),
        "waiting" => Loc.T("chat.queued"),
        "paused" => Loc.T("chat.paused_2"),
        "held" => Loc.T("chat.left_from_before_the_server_stopped"),
        "interrupted" => Loc.T("chat.interrupted"),
        _ => Status,
    };

    public string Preview
    {
        get
        {
            var words = Text.ReplaceLineEndings(" ").Trim();
            if (words.Length == 0) words = Attachments > 0 ? Loc.T("chat.file_s", ("n", Attachments)) : "…";
            return words.Length > 60 ? words[..60] + "…" : words;
        }
    }
}

/// <summary>What the queue bar of one chat says. <see cref="Text"/> is empty when there is nothing to show.</summary>
public sealed record QueueSummary(string Text, bool CanPause, bool CanResume, bool ResendsShown)
{
    public static readonly QueueSummary None = new("", false, false, false);
}

/// <summary>The core's turn queue as last sent (the whole list comes every time).</summary>
public sealed class TurnQueueBoard
{
    private IReadOnlyList<QueuedMessage> items = [];

    public IReadOnlyList<QueuedMessage> For(long chatId) => items.Where(item => item.ChatId == chatId).ToList();

    public void Clear() => items = [];

    /// <summary>
    /// Takes a <c>queue</c> frame. Returns the rows that were dropped without ever reaching the chat
    /// (cancelled here or on another device): their "on its way" bubbles have to go.
    /// A running row that goes is not one of them: its turn ended, and any error has its own frame.
    /// </summary>
    public IReadOnlyList<QueuedMessage> Apply(JsonElement frame)
    {
        var next = frame.A("items").Select(item => new QueuedMessage(
            Number(item, "id"), Number(item, "chatId"), item.S("status"), item.S("text"), (int)Number(item, "attachments"), item.B("sent"),
            item.S("clientId") is { Length: > 0 } client ? client : null,
            // The exact room the turn belongs to (a side or older session); absent = the chat's main session.
            Number(item, "sessionId") is { } room && room > 0 ? room : null)).ToList();
        var kept = next.Select(item => item.Id).ToHashSet();
        var dropped = items.Where(item => !item.Sent && item.Status != "running" && !kept.Contains(item.Id)).ToList();
        items = next;
        return dropped;
    }

    public QueueSummary Summary(long chatId)
    {
        var mine = For(chatId);
        var stopped = mine.Count(item => item.Stopped);
        var waiting = mine.Count(item => item.Status == "waiting");
        if (stopped == 0 && waiting == 0) return QueueSummary.None;
        var text = stopped > 0 ? Loc.T("chat.message_s_held_in_the_queue", ("n", stopped)) : Loc.T("chat.message_s_queued", ("n", waiting));
        if (mine.Any(item => item.Status == "interrupted")) text += " · " + Loc.T("chat.one_was_interrupted");
        return new QueueSummary(text, waiting > 0, stopped > 0, mine.Any(item => item.Stopped && item.Sent));
    }

    private static long Number(JsonElement item, string name) => long.TryParse(item.S(name), out var value) ? value : 0;
}
