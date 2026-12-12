using System.Text.Json;

namespace Mimi.Core.Net;

public enum OutboxState
{
    /// <summary>Not sent yet (or waiting for the next socket after a drop).</summary>
    Queued,
    /// <summary>Sent; waiting for <c>chat-ack</c>, the user message echo, or an error.</summary>
    Sent,
    /// <summary>The core answered: the entry is gone.</summary>
    Acked,
    /// <summary>All the tries were used while the link was silent: the person decides (send again / cancel).</summary>
    Failed,
    /// <summary>The person took the message away: nothing more is sent.</summary>
    Cancelled,
}

/// <param name="Tries">How many times the frame went out (1 = the first send).</param>
/// <param name="NextTry">When it goes out again, or when a silent send is declared failed.</param>
/// <param name="LastSent">The last send; bytes from the core after it mean the link is slow, not dead.</param>
public sealed record OutboxEntry(
    string ClientId,
    string Frame,
    OutboxState State,
    int Tries,
    DateTimeOffset NextTry,
    DateTimeOffset LastSent,
    string? Error = null,
    /// <summary>The last byte seen from the core while this send waited (progress, not a new try).</summary>
    DateTimeOffset AliveAt = default,
    /// <summary>When the frame first left for the core; null = it never did (only this machine has it).</summary>
    DateTimeOffset? FirstSent = null)
{
    public bool Waiting => State is OutboxState.Queued or OutboxState.Sent;

    /// <summary>The frame never went out: cancelling it is only local, nothing to tell the core.</summary>
    public bool StillHere => FirstSent is null;
}

/// <summary>
/// The client-side send queue behind <see cref="MimiSocket"/> (WP3 of the slow-network plan): a
/// <c>chat-send</c> is kept under its <c>clientId</c> until the core answers, sent again with the same id
/// (the core dedups by it), never given up while bytes still arrive from the core, and after the tries are
/// used it stays as <see cref="OutboxState.Failed"/> for "send again" or "cancel".
/// Pure state and a clock handed in by the caller, so the rules are tested without a socket.
/// </summary>
public sealed class Outbox
{
    private readonly object gate = new();
    private readonly Dictionary<string, OutboxEntry> entries = [];
    private int maxTries = 8;
    private TimeSpan firstBackoff = TimeSpan.FromSeconds(1);
    private TimeSpan maxBackoff = TimeSpan.FromSeconds(60);
    private TimeSpan progressGrace = TimeSpan.FromSeconds(5);
    private TimeSpan ackFloor = TimeSpan.Zero;

    /// <summary>One entry was added or changed. May run on a background thread.</summary>
    public event Action<OutboxEntry>? Changed;

    /// <summary>Retries after the first send; the owner may set 5–10 (default 8).</summary>
    public int MaxTries
    {
        get
        {
            lock (gate) return maxTries;
        }
        set
        {
            lock (gate) maxTries = Math.Clamp(value, 5, 10);
        }
    }

    /// <summary>The first retry wait (the slow-network plan: 1 s → 60 s). Tests make it short.</summary>
    public TimeSpan FirstBackoff
    {
        get
        {
            lock (gate) return firstBackoff;
        }
        set
        {
            lock (gate) firstBackoff = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(1);
        }
    }

    public TimeSpan MaxBackoff
    {
        get
        {
            lock (gate) return maxBackoff;
        }
        set
        {
            lock (gate) maxBackoff = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(60);
        }
    }

    /// <summary>How long one arriving byte keeps a send alive after its retry time.</summary>
    public TimeSpan ProgressGrace
    {
        get
        {
            lock (gate) return progressGrace;
        }
        set
        {
            lock (gate) progressGrace = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(5);
        }
    }

    /// <summary>
    /// The least time a send gets for its answer before it goes out again: the socket sets it from the
    /// measured round trip, so a 300 ms link is not sent the same words after 1 s (0 = the backoff alone).
    /// </summary>
    public TimeSpan AckFloor
    {
        get
        {
            lock (gate) return ackFloor;
        }
        set
        {
            lock (gate) ackFloor = value > TimeSpan.Zero ? value : TimeSpan.Zero;
        }
    }

    /// <summary>The upload speed a frame is assumed to leave at (the plan's slow link: 3 KB/s), added to <see cref="AckFloor"/>.</summary>
    public const double AssumedUpBytesPerSecond = 3 * 1024;

    public IReadOnlyList<OutboxEntry> Entries
    {
        get
        {
            lock (gate) return entries.Values.ToList();
        }
    }

    /// <summary>A <c>chat-send</c> frame: the one kind of frame whose arrival the core confirms by <c>clientId</c>.</summary>
    public static bool IsChatSend(string frame, out string clientId)
    {
        clientId = "";
        // Almost every frame is not a chat-send: a substring check keeps the parser out of the hot path.
        if (!frame.Contains("\"chat-send\"", StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(frame);
            var json = document.RootElement;
            if (json.ValueKind != JsonValueKind.Object) return false;
            if (!json.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "chat-send") return false;
            if (!json.TryGetProperty("clientId", out var id) || id.ValueKind != JsonValueKind.String) return false;
            clientId = id.GetString() ?? "";
            return clientId.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Queues a chat-send (a second call with the same id is the same message: ignored).</summary>
    public bool Track(string clientId, string frame, DateTimeOffset now)
    {
        OutboxEntry entry;
        lock (gate)
        {
            if (entries.TryGetValue(clientId, out var known))
            {
                // A failed one is asked again by the person, not by a repeated send.
                if (known.State is OutboxState.Failed or OutboxState.Cancelled) return false;
                return true;
            }
            entry = new OutboxEntry(clientId, frame, OutboxState.Queued, 0, now, now, AliveAt: now);
            entries[clientId] = entry;
        }
        Notify(entry);
        return true;
    }

    /// <summary>Queues the frame when it is a chat-send; true when it was one (tracked or already known).</summary>
    public bool TrackFrame(string frame, DateTimeOffset now)
    {
        if (!IsChatSend(frame, out var clientId)) return false;
        Track(clientId, frame, now);
        return true;
    }

    public bool TryGet(string clientId, out OutboxEntry entry)
    {
        lock (gate) return entries.TryGetValue(clientId, out entry!);
    }

    /// <summary>The waiting entries whose turn it is (a resend after a drop or the backoff).</summary>
    public IReadOnlyList<OutboxEntry> Due(DateTimeOffset now)
    {
        lock (gate) return entries.Values.Where(entry => entry.Waiting && entry.NextTry <= now).OrderBy(entry => entry.NextTry).ToList();
    }

    /// <summary>It goes out now: one more try, next turn after the backoff of that try.</summary>
    public OutboxEntry? MarkSent(string clientId, DateTimeOffset now)
    {
        OutboxEntry sent;
        lock (gate)
        {
            if (!entries.TryGetValue(clientId, out var entry) || !entry.Waiting || entry.NextTry > now) return null;
            var tries = entry.Tries + 1;
            sent = entry with { State = OutboxState.Sent, Tries = tries, LastSent = now, NextTry = now + Wait(tries, entry.Frame), AliveAt = now, FirstSent = entry.FirstSent ?? now };
            entries[clientId] = sent;
        }
        Notify(sent);
        return sent;
    }

    /// <summary>
    /// The clock: a silent send that used all its tries fails; a send with bytes from the core since it went
    /// out is only slow and gets more time without counting as another try. With <paramref name="canSend"/>
    /// false (no socket, or one still connecting) a due turn that cannot go out still counts as a try, so a
    /// link that is really gone ends in "send again / cancel" too — but never while bytes still arrive
    /// (a big <c>welcome</c> loading on a slow link is slow, not gone).
    /// </summary>
    public void Tick(DateTimeOffset now, DateTimeOffset lastInbound, bool canSend = true)
    {
        List<OutboxEntry> changed = [];
        lock (gate)
        {
            foreach (var entry in entries.Values.ToList())
            {
                if (!entry.Waiting || entry.NextTry > now) continue;
                // Online, a queued one simply goes out now: only a send already made waits for an answer.
                if (canSend && entry.State != OutboxState.Sent) continue;
                var alive = entry.AliveAt == default ? entry.LastSent : entry.AliveAt;
                OutboxEntry next;
                if (lastInbound > alive)
                {
                    next = entry with { NextTry = now + progressGrace, AliveAt = now };
                }
                else if (entry.Tries > maxTries)
                {
                    next = entry with { State = OutboxState.Failed };
                }
                else if (!canSend)
                {
                    // A turn the link could not take: counted, and the frame waits queued for the next socket.
                    var tries = entry.Tries + 1;
                    next = entry with { State = OutboxState.Queued, Tries = tries, NextTry = now + Backoff(tries), AliveAt = now };
                }
                else
                {
                    continue; // stays due: the socket sends it again
                }
                entries[entry.ClientId] = next;
                changed.Add(next);
            }
        }
        foreach (var entry in changed) Notify(entry);
    }

    /// <summary>
    /// A new socket is online: everything still waiting goes out on it now (the old socket may have lost
    /// it), not after the backoff the dead link built up. One try more for each, never a new message.
    /// </summary>
    public void Resume(DateTimeOffset now)
    {
        List<OutboxEntry> changed = [];
        lock (gate)
        {
            foreach (var entry in entries.Values.ToList())
            {
                if (!entry.Waiting || (entry.State == OutboxState.Queued && entry.NextTry <= now)) continue;
                var next = entry with { State = OutboxState.Queued, NextTry = now };
                entries[entry.ClientId] = next;
                changed.Add(next);
            }
        }
        foreach (var entry in changed) Notify(entry);
    }

    public bool Ack(string clientId)
    {
        OutboxEntry done;
        lock (gate)
        {
            if (!entries.TryGetValue(clientId, out var entry)) return false;
            done = entry with { State = OutboxState.Acked };
            entries.Remove(clientId);
        }
        Notify(done);
        return true;
    }

    /// <summary>The core refused it (an error with this clientId): no retry, the person sees why.</summary>
    public bool Fail(string clientId, string error)
    {
        OutboxEntry failed;
        lock (gate)
        {
            if (!entries.TryGetValue(clientId, out var entry)) return false;
            failed = entry with { State = OutboxState.Failed, Error = error };
            entries[clientId] = failed;
        }
        Notify(failed);
        return true;
    }

    /// <summary>Takes it away (the cancel button, a queue-cancel). Nothing more goes out for it.</summary>
    public bool Cancel(string clientId) => Cancel(clientId, out _);

    /// <summary>
    /// Takes it away and says whether it had already left for the core (<paramref name="sent"/>):
    /// a frame still only here can be dropped silently, a sent one needs a <c>cancel-send</c>.
    /// False when the outbox does not know it (it was answered already).
    /// </summary>
    public bool Cancel(string clientId, out bool sent)
    {
        OutboxEntry gone;
        lock (gate)
        {
            if (!entries.TryGetValue(clientId, out var entry)) { sent = false; return false; }
            sent = entry.FirstSent is not null;
            gone = entry with { State = OutboxState.Cancelled };
            entries.Remove(clientId);
        }
        Notify(gone);
        return true;
    }

    /// <summary>"Send again" after all the tries failed: the same words under the same clientId (the core dedups).</summary>
    public bool Retry(string clientId, DateTimeOffset now)
    {
        OutboxEntry again;
        lock (gate)
        {
            if (!entries.TryGetValue(clientId, out var entry) || entry.State != OutboxState.Failed) return false;
            again = entry with { State = OutboxState.Queued, Tries = 0, NextTry = now, Error = null };
            entries[clientId] = again;
        }
        Notify(again);
        return true;
    }

    /// <summary>Signed out or closed: nothing stays to be sent for another account.</summary>
    public void Clear()
    {
        List<OutboxEntry> gone;
        lock (gate)
        {
            gone = entries.Values.Select(entry => entry with { State = OutboxState.Cancelled }).ToList();
            entries.Clear();
        }
        foreach (var entry in gone) Notify(entry);
    }

    /// <summary>The backoff of this try, but never less than the frame needs to leave and be answered.</summary>
    private TimeSpan Wait(int tries, string frame)
    {
        var backoff = Backoff(tries);
        if (ackFloor <= TimeSpan.Zero) return backoff;
        var floor = ackFloor + TimeSpan.FromSeconds(System.Text.Encoding.UTF8.GetByteCount(frame) / AssumedUpBytesPerSecond);
        return floor > backoff ? floor : backoff;
    }

    private TimeSpan Backoff(int tries)
    {
        var ticks = firstBackoff.Ticks * Math.Pow(2, Math.Max(0, tries - 1));
        return TimeSpan.FromTicks((long)Math.Min(ticks, maxBackoff.Ticks));
    }

    private void Notify(OutboxEntry entry)
    {
        try
        {
            Changed?.Invoke(entry);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"mimi outbox: a handler failed for {entry.State}: {error}");
        }
    }
}
