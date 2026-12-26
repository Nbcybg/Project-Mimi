using System.Collections.Concurrent;
using System.Text.Json;

namespace Mimi.Core.Desktop;

/// <summary>One file a turn touched; <c>Kind</c> is added, modified, deleted or renamed, <c>State</c> is ready, changed, done or blocked.</summary>
public sealed record TurnFile(string Path, string Name, string Kind, string? From, int? Added, int? Removed, bool Binary, string State, string? Why);

/// <summary>When a turn was undone, where its backup is, and whether it was cut short.</summary>
public sealed record TurnUndone(string At, string BackupDir, bool Interrupted);

/// <summary>One turn: its files, its notes, and whether it can still be undone or redone.</summary>
public sealed record TurnView(string Turn, string Thread, string Root, string StartedAt, IReadOnlyList<TurnFile> Files, IReadOnlyList<string> Notes, string? NoteDetail, TurnUndone? Undone, bool CanUndo, bool CanRedo)
{
    public int Added => Files.Sum(file => file.Added ?? 0);
    public int Removed => Files.Sum(file => file.Removed ?? 0);
    public IReadOnlyList<TurnFile> Changed => Files.Where(file => file.State == "changed").ToList();
    public IReadOnlyList<TurnFile> Blocked => Files.Where(file => file.State == "blocked").ToList();
}

/// <summary>One file the helper left out, and why.</summary>
public sealed record TurnSkipped(string Name, string Why);

/// <summary>The helper's answer to one request, or a push (no <c>Id</c>, with <c>ChangedTurn</c>).</summary>
public sealed record TurnReply(string Id, bool Ok, string? Error, IReadOnlyList<TurnView> Turns, string? Path, string? Diff, bool Truncated, IReadOnlyList<string> Done, IReadOnlyList<TurnSkipped> Skipped, IReadOnlyList<string> Locked, string? BackupDir, string? ChangedTurn);

/// <summary>
/// The turn helper is spoken to over stdin/stdout: a line that starts with <see cref="Prefix"/> holds one
/// JSON object. Parsing is by hand so a missing or odd field never throws.
/// </summary>
public static class TurnUndo
{
    public const string Prefix = "@@mimi-turns@@";

    /// <summary>The reply on a line, or null when the line is not one (another prefix, bad JSON, not an object).</summary>
    public static TurnReply? Parse(string line)
    {
        if (!line.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line[Prefix.Length..]);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var turns = new List<TurnView>();
            foreach (var item in Objects(root, "turns")) turns.Add(Turn(item));
            var skipped = new List<TurnSkipped>();
            foreach (var item in Objects(root, "skipped")) skipped.Add(new TurnSkipped(Text(item, "name"), Text(item, "why")));
            return new TurnReply(Text(root, "id"), Flag(root, "ok"), MaybeText(root, "error"), turns, MaybeText(root, "path"),
                MaybeText(root, "diff"), Flag(root, "truncated"), Texts(root, "done"), skipped, Texts(root, "locked"),
                MaybeText(root, "backupDir"), MaybeText(root, "changed"));
        }
        catch (JsonException)
        {
            // a malformed line can only be a bug; no action is safer than a guess
            return null;
        }
    }

    /// <summary>The request line: its type, id and action, then only the fields that were given.</summary>
    public static object Request(string id, string action, string? turn = null, IReadOnlyList<string>? turns = null, string? thread = null, string? path = null, IReadOnlyList<string>? force = null)
    {
        var message = new Dictionary<string, object?> { ["type"] = "turn-undo", ["id"] = id, ["action"] = action };
        if (turn is not null) message["turn"] = turn;
        if (turns is not null) message["turns"] = turns;
        if (thread is not null) message["thread"] = thread;
        if (path is not null) message["path"] = path;
        if (force is not null) message["force"] = force;
        return message;
    }

    private static TurnView Turn(JsonElement item)
    {
        var files = new List<TurnFile>();
        foreach (var file in Objects(item, "files"))
            files.Add(new TurnFile(Text(file, "path"), Text(file, "name"), Text(file, "kind"), MaybeText(file, "from"),
                MaybeInt(file, "added"), MaybeInt(file, "removed"), Flag(file, "binary"), Text(file, "state"), MaybeText(file, "why")));
        TurnUndone? undone = null;
        if (item.TryGetProperty("undone", out var entry) && entry.ValueKind == JsonValueKind.Object)
            undone = new TurnUndone(Text(entry, "at"), Text(entry, "backupDir"), Flag(entry, "interrupted"));
        return new TurnView(Text(item, "turn"), Text(item, "thread"), Text(item, "root"), Text(item, "startedAt"), files,
            Texts(item, "notes"), MaybeText(item, "noteDetail"), undone, Flag(item, "canUndo"), Flag(item, "canRedo"));
    }

    private static IEnumerable<JsonElement> Objects(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var entry in list.EnumerateArray())
            if (entry.ValueKind == JsonValueKind.Object) yield return entry;
    }

    private static string Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static string? MaybeText(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? MaybeInt(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static bool Flag(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static IReadOnlyList<string> Texts(JsonElement item, string key)
    {
        var texts = new List<string>();
        if (!item.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) return texts;
        foreach (var entry in list.EnumerateArray())
            if (entry.ValueKind == JsonValueKind.String) texts.Add(entry.GetString()!);
        return texts;
    }
}

/// <summary>Asks the PC agent about a turn's changes and hands each reply to whoever asked.</summary>
public sealed class TurnUndoClient(Func<object, bool> send, TimeSpan? wait = null)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<TurnReply>> waiting = new();
    private int next;

    /// <summary>A turn's record was written or changed; the argument is the turn.</summary>
    public event Action<string>? Changed;

    /// <summary>Never throws: "off" when the agent is not running, "timeout" when it did not answer.</summary>
    public async Task<TurnReply> Ask(string action, string? turn = null, IReadOnlyList<string>? turns = null, string? thread = null, string? path = null, IReadOnlyList<string>? force = null)
    {
        var id = $"turn-{Interlocked.Increment(ref next)}";
        var reply = new TaskCompletionSource<TurnReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = reply;
        try
        {
            if (!send(TurnUndo.Request(id, action, turn, turns, thread, path, force))) return Failed(id, "off");
            return await reply.Task.WaitAsync(wait ?? TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
            return Failed(id, "timeout");
        }
        finally
        {
            waiting.TryRemove(id, out _);
        }
    }

    private static TurnReply Failed(string id, string error) => new(id, false, error, [], null, null, false, [], [], [], null, null);

    public void Received(TurnReply reply)
    {
        if (reply.ChangedTurn is { } turn) Changed?.Invoke(turn);
        else if (reply.Id is { } id && waiting.TryGetValue(id, out var source)) source.TrySetResult(reply);
    }
}
