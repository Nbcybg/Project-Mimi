using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Net;

public abstract record SocketState
{
    public sealed record Idle : SocketState;
    public sealed record Connecting : SocketState;
    public sealed record Online(ServerFrame.Welcome Welcome) : SocketState;
    /// <summary>Lost; tries again by itself after <see cref="RetryIn"/>.</summary>
    public sealed record Offline(TimeSpan RetryIn) : SocketState;
    /// <summary>close 4003: the token no longer works. Never retried.</summary>
    public sealed record SignedOut : SocketState;
    /// <summary>close 4426: this app is older than the core serves. Never retried.</summary>
    public sealed record AppTooOld : SocketState;
    /// <summary>close 4029: too many wrong tokens from this address. Retried after 15 minutes.</summary>
    public sealed record RateLimited : SocketState;
}

/// <summary>The bits of a WebSocket the client needs; tests give a fake one.</summary>
public interface IWebSocketConnection : IDisposable
{
    Task ConnectAsync(Uri url, CancellationToken cancel);
    Task SendAsync(string text, CancellationToken cancel);
    /// <summary>The next text frame, or null with the close code when the socket ended.</summary>
    Task<(string? Text, int? CloseCode)> ReceiveAsync(CancellationToken cancel);
    /// <summary>Every piece of a frame as it arrives (not only a whole frame): liveness counts bytes.</summary>
    event Action<int>? BytesReceived;
    /// <summary>True when this connection decompresses frames (permessage-deflate): the counts above are inflated sizes, not wire sizes (B3).</summary>
    bool Deflating => false;
    void Abort();
}

public sealed class ClientWebSocketConnection : IWebSocketConnection
{
    // No Origin header and no keep-alive pings of our own at this level: the core pings us (realtime.md 7.1).
    private readonly ClientWebSocket socket = new() { Options = { KeepAliveInterval = TimeSpan.FromSeconds(30) } };
    private readonly SemaphoreSlim sending = new(1, 1);

    /// <summary>
    /// Hosts where a compressed socket broke right after it opened (a proxy that dropped the server's
    /// answer to the offer, realtime.md §9.7): after two in a row they get <c>?deflate=0</c> and no offer.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> DeflateBreaks = new(StringComparer.OrdinalIgnoreCase);
    private string host = "";
    private bool deflating;
    private DateTime connectedAt;

    public event Action<int>? BytesReceived;

    /// <summary>Deflate was offered on this socket (see <see cref="MimiSocket"/>'s wire-size estimate for the speed reading, B3).</summary>
    public bool Deflating => deflating;

    /// <summary>JSON with Thai text shrinks 5–10 times: the slow-network plan's biggest single win (core API 3 offers it).</summary>
    public static bool DeflateOffFor(string authority) => DeflateBreaks.TryGetValue(authority, out var breaks) && breaks >= 2;

    public Task ConnectAsync(Uri url, CancellationToken cancel)
    {
        host = url.Authority;
        if (DeflateOffFor(host))
        {
            var builder = new UriBuilder(url);
            builder.Query = string.IsNullOrEmpty(builder.Query) ? "deflate=0" : builder.Query.TrimStart('?') + "&deflate=0";
            url = builder.Uri;
        }
        else
        {
            // A core that does not take it answers without the extension: plain frames, as before.
            socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
            deflating = true;
        }
        connectedAt = DateTime.UtcNow;
        return socket.ConnectAsync(url, cancel);
    }

    /// <summary>
    /// A compressed frame that was never agreed (reserved bit set, close 1002) in the first seconds of a
    /// compressed socket counts against its host; a plain network drop does not, so a flaky link keeps
    /// its compression.
    /// </summary>
    internal static bool IsDeflateBreak(WebSocketException? error, int? closeCode) =>
        closeCode == (int)WebSocketCloseStatus.ProtocolError
        || (error?.Message.Contains("reserved bit", StringComparison.OrdinalIgnoreCase) ?? false);

    private void Broke(WebSocketException? error, int? closeCode)
    {
        if (!deflating || DateTime.UtcNow - connectedAt > TimeSpan.FromSeconds(10) || !IsDeflateBreak(error, closeCode)) return;
        DeflateBreaks.AddOrUpdate(host, 1, (_, breaks) => breaks + 1);
    }

    /// <summary>A compressed socket that worked for a while clears the host's record.</summary>
    private void Worked()
    {
        if (deflating && DateTime.UtcNow - connectedAt > TimeSpan.FromSeconds(30) && DeflateBreaks.TryGetValue(host, out var breaks) && breaks < 2) DeflateBreaks.TryRemove(host, out _);
    }

    public async Task SendAsync(string text, CancellationToken cancel)
    {
        await sending.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancel).ConfigureAwait(false);
        }
        finally
        {
            sending.Release();
        }
    }

    public async Task<(string? Text, int? CloseCode)> ReceiveAsync(CancellationToken cancel)
    {
        // A small buffer on purpose: ClientWebSocket only hands data over when the buffer is full
        // (or the frame ended), so 4 KB is what makes "bytes are still arriving" visible on a
        // 5 KB/s link instead of one update after a whole 100 KB frame.
        var buffer = new byte[4 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer, cancel).ConfigureAwait(false);
            }
            catch (WebSocketException error)
            {
                Broke(error, (int?)socket.CloseStatus);
                return (null, (int?)socket.CloseStatus);
            }
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Broke(null, (int?)result.CloseStatus);
                return (null, (int?)result.CloseStatus);
            }
            if (result.Count > 0) BytesReceived?.Invoke(result.Count);
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                Worked();
                if (result.MessageType != WebSocketMessageType.Text) return ("", null);
                return (Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length), null);
            }
        }
    }

    public void Abort() => socket.Abort();

    public void Dispose()
    {
        socket.Dispose();
        sending.Dispose();
    }
}

/// <summary>
/// The one WebSocket to <c>/ws</c> (docs/native/realtime.md): <c>hello</c> first, an app-level ping every
/// 25 s, a fresh socket when no byte was heard for a while, backoff 1 s → 15 s, and no retry after the
/// core said the token is dead (4003) or the app too old (4426). Same rules as the Android MimiSocket.
/// A send is kept in an <see cref="Outbox"/> until the core confirms it by <c>clientId</c>.
/// </summary>
public sealed class MimiSocket : IDisposable
{
    private readonly Func<IWebSocketConnection> connect;
    private readonly Func<(string? Server, string? Token)> session;
    private readonly string appVersion;
    private readonly object gate = new();
    private readonly LinkedList<string> waiting = new();
    /// <summary>Frames that must not wait for <c>welcome</c> (the plan's abort / cancel / permission answer).</summary>
    private readonly LinkedList<string> urgent = new();
    private const int MaxWaiting = 100;
    private readonly Outbox outbox = new();
    private readonly TimeSpan ping;
    private readonly TimeSpan quiet;
    private readonly TimeSpan probeWait;
    private readonly TimeSpan tick;
    private readonly TimeSpan? fixedDeadAfter;
    private IWebSocketConnection? probed;
    private IWebSocketConnection? socket;
    private CancellationTokenSource? run;
    /// <summary>The outbox clock while no socket is online; lives from Start to Stop.</summary>
    private CancellationTokenSource? clock;
    private DateTime helloSentAt;
    private int generation;
    private TimeSpan retry = TimeSpan.FromSeconds(1);
    private DateTime lastTraffic;
    private DateTime lastInbound;
    /// <summary>The last complete frame that was not a pong: a pong keeps the socket alive but says nothing about a send.</summary>
    private DateTime lastData;
    private DateTime onlineSince;
    private DateTime pingSentAt;
    private double rttMs;
    /// <summary>Cumulative size the speed reading uses: wire bytes, estimated on a deflated socket (B3).</summary>
    private long inboundBytes;
    /// <summary>
    /// How much inflated size one deflated wire byte typically stands for. ClientWebSocket hands us only
    /// decompressed counts, so the true compressed size is not measurable from here; JSON (Thai text
    /// above all) deflates about 5–10×, and 5 is the conservative end. This only feeds the speed
    /// reading (<see cref="BytesPerSecond"/>/<see cref="SlowLink"/>): liveness timestamps and the
    /// in-frame progress count keep using the inflated counts untouched.
    /// </summary>
    private const double DeflateWireDivisor = 5;
    private readonly List<(DateTime At, long Total)> traffic = [];
    private bool receiving;
    /// <summary>Bytes of the frame being received now (a pong is tiny, a real frame is not).</summary>
    private int partial;
    private bool wanted;
    private SocketState state = new SocketState.Idle();
    /// <summary>
    /// Priority frames written on the current socket that no byte from the core has followed yet
    /// (WP2b): a socket that died without telling anyone swallows a stop; when nothing at all comes
    /// back in <see cref="UrgentAnswerWithin"/> the socket is dropped and they go out on a new one.
    /// </summary>
    private readonly List<(string Frame, DateTime At)> urgentUnanswered = [];
    private TimeSpan urgentAnswerFloor = TimeSpan.FromSeconds(8);

    public MimiSocket(Func<IWebSocketConnection> connect, Func<(string? Server, string? Token)> session, string appVersion, TimeSpan? pingEvery = null,
        TimeSpan? quietAfter = null, TimeSpan? probeFor = null, TimeSpan? deadAfter = null, TimeSpan? tickEvery = null)
    {
        this.connect = connect;
        this.session = session;
        this.appVersion = appVersion;
        ping = pingEvery ?? TimeSpan.FromSeconds(25);
        quiet = quietAfter ?? TimeSpan.FromSeconds(12);
        probeWait = probeFor ?? TimeSpan.FromSeconds(15);
        fixedDeadAfter = deadAfter;
        tick = tickEvery ?? TimeSpan.FromSeconds(1);
        if (int.TryParse(Environment.GetEnvironmentVariable("MIMI_OUTBOX_RETRIES"), out var retries)) outbox.MaxTries = retries;
    }

    public event Action<ServerFrame>? Frame;
    /// <summary>Every frame but pongs and chat events as JSON, after <see cref="Frame"/>: (type, frame).</summary>
    public event Action<string, JsonElement>? Raw;
    public event Action<SocketState>? StateChanged;

    /// <summary>The sends waiting for the core's confirmation (WP3).</summary>
    public Outbox Outbox => outbox;

    public SocketState State
    {
        get
        {
            lock (gate) return state;
        }
    }

    public bool IsOnline => State is SocketState.Online;

    /// <summary>Wire bytes a second from the core over the last few seconds (estimated when deflated, B3); 0 when nothing was measured.</summary>
    public double BytesPerSecond
    {
        get
        {
            lock (gate)
            {
                if (traffic.Count < 2) return 0;
                var first = traffic[0];
                var last = traffic[^1];
                var seconds = (last.At - first.At).TotalSeconds;
                return seconds < 0.5 ? 0 : (last.Total - first.Total) / seconds;
            }
        }
    }

    /// <summary>The link is moving far under what a normal network does (the plan's 20 KB/s), judged only when enough bytes were seen to mean it.</summary>
    public bool SlowLink
    {
        get
        {
            lock (gate)
            {
                if (traffic.Count < 2) return false;
                var first = traffic[0];
                var last = traffic[^1];
                var bytes = last.Total - first.Total;
                var seconds = (last.At - first.At).TotalSeconds;
                // A pong or two is not a measurement: a real frame or stream moves kilobytes.
                if (seconds < 2 || bytes < 8 * 1024) return false;
                return bytes / seconds < 20 * 1024;
            }
        }
    }

    /// <summary>
    /// How long a written stop / cancel / permission answer may go without a single byte back from
    /// the core before the socket counts as dead (8 s). Not scaled by the measured round trip: that one
    /// is a whole frame (hello → a big welcome on a slow link reads seconds), while this waits only for
    /// the first byte of anything - a pong, the stream going on - which a live link sends within its latency.
    /// Tests shorten it.
    /// </summary>
    public TimeSpan UrgentAnswerWithin
    {
        get
        {
            lock (gate) return urgentAnswerFloor;
        }
        set
        {
            lock (gate) urgentAnswerFloor = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(8);
        }
    }

    /// <summary>The last byte from the core (for tests and the outbox's "still moving, not dead" rule).</summary>
    public DateTime LastInbound
    {
        get
        {
            lock (gate) return lastInbound;
        }
    }

    private void SetState(SocketState next)
    {
        lock (gate) state = next;
        StateChanged?.Invoke(next);
    }

    /// <summary>Connects (and keeps reconnecting) while a token is stored.</summary>
    public void Start()
    {
        lock (gate)
        {
            wanted = true;
            if (clock is null)
            {
                clock = new CancellationTokenSource();
                var ticking = clock.Token;
                _ = Task.Run(() => Clock(ticking));
            }
            if (socket is not null) return;
        }
        var (server, token) = session();
        if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(token)) return;
        IWebSocketConnection mine;
        int number;
        CancellationTokenSource cancel;
        lock (gate)
        {
            if (socket is not null) return;
            run?.Cancel();
            run = cancel = new CancellationTokenSource();
            number = ++generation;
            socket = mine = connect();
            lastTraffic = DateTime.UtcNow;
            lastData = lastInbound;
            onlineSince = DateTime.UtcNow;
            helloSentAt = default;
            traffic.Clear();
            inboundBytes = 0;
            receiving = false;
            partial = 0;
            rttMs = 0;
            pingSentAt = default;
            urgentUnanswered.Clear();
        }
        SetState(new SocketState.Connecting());
        _ = Task.Run(() => Loop(mine, number, ServerAddress.WebSocketUrl(server), token, cancel.Token));
    }

    /// <summary>Closes for good (sign-out).</summary>
    public void Stop()
    {
        IWebSocketConnection? old;
        lock (gate)
        {
            wanted = false;
            generation++;
            run?.Cancel();
            run = null;
            clock?.Cancel();
            clock = null;
            old = socket;
            socket = null;
            waiting.Clear();
            urgent.Clear();
        }
        outbox.Clear();
        old?.Abort();
        old?.Dispose();
        SetState(new SocketState.Idle());
    }

    /// <summary>
    /// Back on screen / network back. A socket that heard nothing for a while may be dead (the computer slept) —
    /// or only idle, as the next ping is up to 25 s away and a desktop window gets the focus all the time. So an
    /// online one is asked first (a ping) and replaced only when nothing comes back; one still connecting that
    /// long is replaced at once.
    /// </summary>
    public void Wake()
    {
        IWebSocketConnection? current;
        bool online;
        DateTime last;
        lock (gate)
        {
            wanted = true;
            current = socket;
            online = state is SocketState.Online;
            last = lastTraffic;
        }
        if (current is not null)
        {
            if (DateTime.UtcNow - last <= quiet) return;
            if (online) _ = Probe(current);
            else DropAndRetry(current, TimeSpan.Zero);
        }
        else if (State is not (SocketState.SignedOut or SocketState.AppTooOld))
        {
            lock (gate) retry = TimeSpan.FromSeconds(1);
            Start();
        }
    }

    private async Task Probe(IWebSocketConnection current)
    {
        // The focus can come back several times while one answer is awaited: one question at a time.
        lock (gate)
        {
            if (ReferenceEquals(probed, current)) return;
            probed = current;
        }
        try
        {
            var asked = DateTime.UtcNow;
            // Not awaited: a send into a dead connection may not return, and the wait below must still end.
            _ = SendQuietly(current, ClientFrames.Simple("ping"));
            var deadline = asked + probeWait;
            while (true)
            {
                DateTime last;
                lock (gate) last = lastTraffic;
                if (last >= asked) return; // a byte came back: alive, however slow
                if (DateTime.UtcNow >= deadline)
                {
                    DropAndRetry(current, TimeSpan.Zero); // does nothing for a socket already replaced
                    return;
                }
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(probed, current)) probed = null;
            }
        }
    }

    /// <summary>Sends now, or once the next <c>welcome</c> arrives (at most 100 waiting frames).</summary>
    public void Send(string frame) => Send(frame, priority: false);

    /// <summary>
    /// <paramref name="priority"/> puts the frame at the head of the queue and sends it also while the socket
    /// is still loading <c>welcome</c> (the plan's cancel / permission answers, WP2b). With no socket it wakes
    /// one at once, skipping the retry backoff, because a cancel is worth nothing an hour later.
    /// </summary>
    public void Send(string frame, bool priority)
    {
        // A stop, a cancel and a permission answer never wait behind anything, whoever sends them.
        priority |= Jumps(frame);
        if (outbox.TrackFrame(frame, DateTimeOffset.UtcNow))
        {
            IWebSocketConnection? tracked;
            int number;
            lock (gate)
            {
                tracked = state is SocketState.Online ? socket : null;
                number = generation;
            }
            if (tracked is not null) PumpOutbox(tracked, number);
            else if (priority) WakeNow();
            return;
        }
        IWebSocketConnection? current;
        lock (gate)
        {
            // A normal frame waits for welcome; a priority one (cancel, permission answer) may go
            // once hello is out - even while the socket is still reading a big welcome.
            current = state is SocketState.Online ? socket : priority && helloSentAt != default ? socket : null;
            if (current is null)
            {
                var queue = priority ? urgent : waiting;
                if (queue.Count < MaxWaiting) queue.AddLast(frame);
            }
        }
        if (current is not null)
        {
            _ = SendOrKeep(current, frame, priority);
            return;
        }
        if (priority) WakeNow();
    }

    /// <summary>
    /// The frames that must never wait: a stop, a cancel of one message, a permission answer the
    /// agent is blocked on (WP2b). They are tiny, so jumping the queue costs nothing.
    /// </summary>
    internal static bool Jumps(string frame) =>
        frame.StartsWith("{\"type\":\"abort\"", StringComparison.Ordinal)
        || frame.StartsWith("{\"type\":\"cancel-send\"", StringComparison.Ordinal)
        || frame.StartsWith("{\"type\":\"permission-response\"", StringComparison.Ordinal);

    /// <summary>
    /// Takes frames that are still only here out of the queues (the person cancelled them):
    /// nothing for them is ever sent. Returns how many went.
    /// </summary>
    public int Withdraw(Func<string, bool> match)
    {
        lock (gate)
        {
            var removed = 0;
            foreach (var queue in new[] { urgent, waiting })
            {
                var node = queue.First;
                while (node is not null)
                {
                    var next = node.Next;
                    if (match(node.Value))
                    {
                        queue.Remove(node);
                        removed++;
                    }
                    node = next;
                }
            }
            return removed;
        }
    }

    /// <summary>A priority frame needs a socket now: reconnect at once instead of after the backoff.</summary>
    private void WakeNow()
    {
        lock (gate)
        {
            if (!wanted || socket is not null) return;
            if (state is SocketState.SignedOut or SocketState.AppTooOld) return;
            // Start cancels the pending retry (it waits on the run token) and connects now; the
            // backoff value stays as it was, so a forced try that fails does not start a storm.
        }
        Start();
    }

    /// <summary>Sends what the outbox has due now (a "send again" should not wait for the next tick).</summary>
    public void Pump()
    {
        IWebSocketConnection? live;
        int number;
        lock (gate)
        {
            live = state is SocketState.Online ? socket : null;
            number = generation;
        }
        if (live is not null) PumpOutbox(live, number);
    }

    private static async Task<bool> SendQuietly(IWebSocketConnection connection, string frame)
    {
        try
        {
            await connection.SendAsync(frame, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // the receive loop notices the dead socket and reconnects
            return false;
        }
    }

    /// <summary>
    /// Frames a broken socket did not take go back to the head of their queue, in order (B5): the
    /// flushes lift whole queues before writing, so without this a failure mid-flush lost the frame
    /// it broke on and everything behind it. Frames already written are not in <paramref name="from"/>'s
    /// range, so nothing goes out twice. A superseded socket (stopped, or already replaced) puts
    /// nothing back — its frames were dropped or requeued by whoever superseded it.
    /// </summary>
    private void PutBack(int number, string[] frames, int from, int urgentCount)
    {
        lock (gate)
        {
            if (number != generation) return;
            for (var i = frames.Length - 1; i >= from; i--)
            {
                var queue = i < urgentCount ? urgent : waiting;
                if (queue.Count < MaxWaiting && !queue.Contains(frames[i])) queue.AddFirst(frames[i]);
            }
        }
    }

    /// <summary>A frame that did not go out stays at the front of its queue: the next socket sends it.</summary>
    private async Task SendOrKeep(IWebSocketConnection mine, string frame, bool priority)
    {
        if (await SendQuietly(mine, frame).ConfigureAwait(false))
        {
            if (priority) await Unanswered(mine, frame).ConfigureAwait(false);
            return;
        }
        lock (gate)
        {
            var queue = priority ? urgent : waiting;
            if (queue.Count < MaxWaiting) queue.AddFirst(frame);
        }
        if (priority) WakeNow();
    }

    private void DropAndRetry(IWebSocketConnection current, TimeSpan delay)
    {
        lock (gate)
        {
            if (!ReferenceEquals(socket, current)) return;
            generation++;
            socket = null;
        }
        current.Abort();
        current.Dispose();
        ScheduleRetry(delay);
    }

    private void ScheduleRetry(TimeSpan delay)
    {
        CancellationToken cancel;
        lock (gate)
        {
            if (!wanted) return;
            cancel = run?.Token ?? CancellationToken.None;
        }
        SetState(new SocketState.Offline(delay));
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cancel).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            Start();
        });
    }

    private bool Current(int number)
    {
        lock (gate) return number == generation;
    }

    private void OnBytes(int number, int count, bool deflating)
    {
        lock (gate)
        {
            if (number != generation) return;
            var now = DateTime.UtcNow;
            lastInbound = lastTraffic = now;
            // The speed reading counts estimated wire bytes on a deflated socket (B3); the timestamps
            // above and the partial-frame count below keep the as-reported sizes, so liveness and
            // "still arriving" see exactly what they saw before.
            inboundBytes += deflating ? (long)(count / DeflateWireDivisor) : count;
            traffic.Add((now, inboundBytes));
            while (traffic.Count > 0 && now - traffic[0].At > TimeSpan.FromSeconds(10)) traffic.RemoveAt(0);
            receiving = true;
            partial += count;
            // The core is talking on this socket: what was written before this byte got through.
            urgentUnanswered.Clear();
        }
    }

    /// <summary>
    /// A priority frame is on the wire: it waits for any byte back, and a ping goes after it so a live
    /// but quiet link answers at once (a permission answer may not be followed by anything else).
    /// </summary>
    private async Task Unanswered(IWebSocketConnection mine, string frame, bool probe = true)
    {
        lock (gate)
        {
            if (!ReferenceEquals(socket, mine)) return;
            urgentUnanswered.Add((frame, DateTime.UtcNow));
            // Before welcome only hello may go out: welcome itself is the answer then.
            probe = probe && helloSentAt != default && state is SocketState.Online && pingSentAt == default;
            if (probe) pingSentAt = DateTime.UtcNow;
        }
        if (probe) await SendQuietly(mine, ClientFrames.Simple("ping")).ConfigureAwait(false);
    }

    /// <summary>
    /// Nothing came back after a stop / cancel for <see cref="UrgentAnswerWithin"/>: the socket died
    /// without a close. The frames go back to the head of the urgent queue and a new socket is made now.
    /// </summary>
    private bool UrgentLost(IWebSocketConnection mine)
    {
        lock (gate)
        {
            if (!ReferenceEquals(socket, mine) || urgentUnanswered.Count == 0) return false;
            if (DateTime.UtcNow - urgentUnanswered[0].At <= UrgentAnswerWithin) return false;
            for (var i = urgentUnanswered.Count - 1; i >= 0; i--)
            {
                if (!urgent.Contains(urgentUnanswered[i].Frame)) urgent.AddFirst(urgentUnanswered[i].Frame);
            }
            urgentUnanswered.Clear();
            return true;
        }
    }

    private async Task Loop(IWebSocketConnection mine, int number, Uri url, string token, CancellationToken cancel)
    {
        int? closeCode = null;
        using var heartbeat = new CancellationTokenSource();
        void bytes(int count) => OnBytes(number, count, mine.Deflating);
        mine.BytesReceived += bytes;
        try
        {
            await mine.ConnectAsync(url, cancel).ConfigureAwait(false);
            lock (gate)
            {
                lastTraffic = DateTime.UtcNow;
                onlineSince = DateTime.UtcNow;
            }
            await mine.SendAsync(ClientHello.Frame(token, appVersion), cancel).ConfigureAwait(false);
            // hello is on the wire: a cancel / permission answer no longer has to wait for welcome.
            string[] early;
            lock (gate)
            {
                if (number != generation) return;
                helloSentAt = DateTime.UtcNow;
                early = [.. urgent];
                urgent.Clear();
            }
            for (var i = 0; i < early.Length; i++)
            {
                try
                {
                    await mine.SendAsync(early[i], cancel).ConfigureAwait(false);
                }
                catch (Exception error) when (error is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
                {
                    PutBack(number, early, i, early.Length);
                    throw;
                }
                // welcome is the answer that is coming anyway: no ping before it.
                await Unanswered(mine, early[i], probe: false).ConfigureAwait(false);
            }
            _ = Heartbeat(mine, number, heartbeat.Token);
            while (!cancel.IsCancellationRequested)
            {
                var (text, code) = await mine.ReceiveAsync(cancel).ConfigureAwait(false);
                if (text is null)
                {
                    closeCode = code;
                    break;
                }
                if (!Current(number)) return;
                lock (gate)
                {
                    lastTraffic = DateTime.UtcNow;
                    receiving = false;
                    partial = 0;
                }
                var frame = FrameParser.Parse(text);
                if (frame is not ServerFrame.Pong)
                {
                    lock (gate) lastData = DateTime.UtcNow;
                }
                if (frame is ServerFrame.Welcome welcome)
                {
                    string[] queued;
                    int urgentCount;
                    lock (gate)
                    {
                        urgentCount = urgent.Count;
                        queued = [.. urgent, .. waiting];
                        urgent.Clear();
                        waiting.Clear();
                        // hello → welcome is the first round trip of this socket (an upper bound: welcome
                        // may be big); the pings refine it.
                        if (rttMs == 0 && helloSentAt != default) rttMs = (DateTime.UtcNow - helloSentAt).TotalMilliseconds;
                    }
                    UpdateAckFloor();
                    SetState(new SocketState.Online(welcome));
                    for (var i = 0; i < queued.Length; i++)
                    {
                        try
                        {
                            await mine.SendAsync(queued[i], cancel).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
                        {
                            PutBack(number, queued, i, urgentCount);
                            throw;
                        }
                        if (i < urgentCount) await Unanswered(mine, queued[i]).ConfigureAwait(false);
                    }
                    // What waited for the old socket goes out on this one now, not after the dead link's backoff.
                    outbox.Resume(DateTimeOffset.UtcNow);
                    PumpOutbox(mine, number);
                }
                if (frame is ServerFrame.Pong) AnsweredPing();
                if (frame is not ServerFrame.Pong) Deliver(frame);
                Confirmed(text, frame);
                // The management screens read frames as plain JSON (all but the stream's own events).
                if (Raw is not null && frame is not (ServerFrame.Pong or ServerFrame.ChatEvent)) DeliverRaw(text);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
        {
        }
        finally
        {
            mine.BytesReceived -= bytes;
            heartbeat.Cancel();
        }
        Ended(mine, number, closeCode);
    }

    /// <summary>What the core said about a send: its ack, the user message echo, or a refusal.</summary>
    private void Confirmed(string text, ServerFrame frame)
    {
        switch (frame)
        {
            case ServerFrame.ChatMessage echo when echo.Message.ClientId is { } clientId:
                outbox.Ack(clientId);
                break;
            case ServerFrame.Error error when error.ClientId is { } refused:
                outbox.Fail(refused, error.Code is null ? error.Message : $"[{error.Code}] {error.Message}");
                break;
            case ServerFrame.Unknown { Type: "chat-ack" }:
                try
                {
                    using var document = JsonDocument.Parse(text);
                    if (document.RootElement.TryGetProperty("clientId", out var id) && id.ValueKind == JsonValueKind.String) outbox.Ack(id.GetString()!);
                }
                catch (JsonException)
                {
                }
                break;
            case ServerFrame.Unknown { Type: "chat-cancelled" }:
                // The core will not run this send (dropped / aborted / unknown): stop retrying it.
                try
                {
                    using var document = JsonDocument.Parse(text);
                    if (document.RootElement.TryGetProperty("clientId", out var id) && id.ValueKind == JsonValueKind.String) outbox.Cancel(id.GetString()!);
                }
                catch (JsonException)
                {
                }
                break;
        }
    }

    private void AnsweredPing()
    {
        lock (gate)
        {
            if (pingSentAt == default) return;
            var roundTrip = (DateTime.UtcNow - pingSentAt).TotalMilliseconds;
            rttMs = rttMs == 0 ? roundTrip : rttMs * 0.8 + roundTrip * 0.2;
            pingSentAt = default;
        }
        UpdateAckFloor();
    }

    /// <summary>A send waits at least three round trips (at most 20 s) for its answer before going out again.</summary>
    private void UpdateAckFloor()
    {
        double rtt;
        lock (gate) rtt = rttMs;
        outbox.AckFloor = TimeSpan.FromMilliseconds(Math.Min(20_000, rtt * 3));
    }

    private TimeSpan DeadAfter()
    {
        lock (gate)
        {
            if (fixedDeadAfter is { } fixedValue) return fixedValue;
            var byPing = ping + TimeSpan.FromSeconds(5);
            var byRtt = TimeSpan.FromMilliseconds(rttMs * 4);
            return TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(30).Ticks, Math.Max(byPing.Ticks, byRtt.Ticks)));
        }
    }

    private void DeliverRaw(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var json = document.RootElement.Clone();
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String) Raw?.Invoke(type.GetString()!, json);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"mimi socket: a raw handler failed: {error}");
        }
    }

    /// <summary>A screen that trips over one frame must not take the connection down with it.</summary>
    private void Deliver(ServerFrame frame)
    {
        try
        {
            Frame?.Invoke(frame);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"mimi socket: a handler failed on {frame.GetType().Name}: {error}");
        }
    }

    /// <summary>What counts as "the core is still answering" for a send.</summary>
    private DateTimeOffset Progress()
    {
        lock (gate)
        {
            // A frame still arriving counts while its bytes are fresh; once they stop it is a stalled
            // frame, and a pong is never progress for a send.
            var moving = receiving && partial >= 512 && DateTime.UtcNow - lastInbound <= outbox.ProgressGrace;
            return new DateTimeOffset(moving ? DateTime.UtcNow : lastData, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// The outbox's clock while no socket is online (connecting, waiting to reconnect, a handshake that
    /// hangs): the tries still count, so a link that is gone ends in "send again / cancel".
    /// </summary>
    private async Task Clock(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(tick, cancel).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            if (State is SocketState.Online) continue;
            outbox.Tick(DateTimeOffset.UtcNow, Progress(), canSend: false);
        }
    }

    private void PumpOutbox(IWebSocketConnection mine, int number)
    {
        if (!Current(number)) return;
        var now = DateTimeOffset.UtcNow;
        // Before welcome nothing but hello goes out (realtime.md §2): the try is counted, the frame waits.
        if (State is not SocketState.Online)
        {
            outbox.Tick(now, Progress(), canSend: false);
            return;
        }
        outbox.Tick(now, Progress());
        foreach (var entry in outbox.Due(now))
        {
            if (!Current(number)) return;
            if (outbox.MarkSent(entry.ClientId, now) is not { } sent) continue;
            _ = SendQuietly(mine, sent.Frame);
        }
    }

    private async Task Heartbeat(IWebSocketConnection mine, int number, CancellationToken cancel)
    {
        var lastPing = DateTime.UtcNow;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(tick, cancel).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            if (!Current(number)) return;
            PumpOutbox(mine, number);
            DateTime last;
            bool inFrame;
            lock (gate)
            {
                last = lastTraffic;
                inFrame = receiving;
            }
            var now = DateTime.UtcNow;
            // No byte at all for long enough: dead, whatever a partial frame says.
            if (now - last > DeadAfter())
            {
                DropAndRetry(mine, TimeSpan.Zero);
                return;
            }
            // A stop went out and not one byte came back: do not wait the full dead time for it (WP2b).
            if (UrgentLost(mine))
            {
                DropAndRetry(mine, TimeSpan.Zero);
                return;
            }
            // A ping is a liveness question; while a frame is arriving the answer is already there,
            // and a ping into a full pipe would only wait behind it.
            if (inFrame || now - lastPing < ping) continue;
            lastPing = now;
            lock (gate) pingSentAt = now;
            await SendQuietly(mine, ClientFrames.Simple("ping")).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the core made no progress for <paramref name="quiet"/> (counted from now or the last
    /// progress, whichever is later): a long answer still streaming never trips a timeout, but a pong
    /// does not count as progress (B2) — pongs arrive every ping interval forever, answers do not.
    /// Progress is <see cref="Progress"/>: the last frame that was not a pong, or a frame arriving now.
    /// </summary>
    public async Task WaitForSilence(TimeSpan quiet, CancellationToken cancel = default)
    {
        var started = DateTime.UtcNow;
        while (true)
        {
            var progress = Progress().UtcDateTime;
            var last = progress > started ? progress : started;
            var left = quiet - (DateTime.UtcNow - last);
            if (left <= TimeSpan.Zero) return;
            try
            {
                await Task.Delay(left < TimeSpan.FromMilliseconds(250) ? left : TimeSpan.FromMilliseconds(250), cancel).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }

    private void Ended(IWebSocketConnection mine, int number, int? code)
    {
        TimeSpan wait;
        lock (gate)
        {
            if (number != generation) return;
            socket = null;
            // A socket that lived a while earns the first step again; one that died right after
            // welcome keeps backing off (the plan: no 1 s reset when it dies again in < 30 s).
            if (DateTime.UtcNow - onlineSince > TimeSpan.FromSeconds(30)) retry = TimeSpan.FromSeconds(1);
            wait = Jitter(retry);
            retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromSeconds(15).Ticks));
        }
        mine.Dispose();
        switch (code)
        {
            case CloseCodes.InvalidToken:
                SetState(new SocketState.SignedOut());
                break;
            case CloseCodes.ClientTooOld:
                SetState(new SocketState.AppTooOld());
                break;
            case CloseCodes.RateLimited:
                SetState(new SocketState.RateLimited());
                ScheduleRetryQuiet(TimeSpan.FromMinutes(15));
                break;
            default:
                ScheduleRetry(wait);
                break;
        }
    }

    /// <summary>±20% so many clients do not come back at the same moment.</summary>
    private static TimeSpan Jitter(TimeSpan wait)
    {
        var factor = 0.8 + Random.Shared.NextDouble() * 0.4;
        return TimeSpan.FromTicks((long)(wait.Ticks * factor));
    }

    private void ScheduleRetryQuiet(TimeSpan delay)
    {
        CancellationToken cancel;
        lock (gate)
        {
            if (!wanted) return;
            cancel = run?.Token ?? CancellationToken.None;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cancel).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            Start();
        });
    }

    public void Dispose() => Stop();
}
