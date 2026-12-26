using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;
using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>A socket the test plays the core's part on.</summary>
public sealed class FakeSocket : IWebSocketConnection
{
    private readonly Channel<(string? Text, int? Code)> incoming = Channel.CreateUnbounded<(string?, int?)>();
    public List<string> Sent { get; } = [];
    public Uri? Url { get; private set; }
    /// <summary>Set to simulate a permessage-deflate link: the byte counts pushed are after inflate (B3).</summary>
    public bool Deflating { get; set; }
    /// <summary>Frames matching this fail to write (the socket broke mid-send, B5); they are not recorded as sent.</summary>
    public Func<string, bool>? FailSendWhen;

    public event Action<int>? BytesReceived;

    public Task ConnectAsync(Uri url, CancellationToken cancel)
    {
        Url = url;
        return Task.CompletedTask;
    }

    public Task SendAsync(string text, CancellationToken cancel)
    {
        if (FailSendWhen?.Invoke(text) == true) throw new WebSocketException("the socket broke while sending");
        lock (Sent) Sent.Add(text);
        return Task.CompletedTask;
    }

    public async Task<(string? Text, int? CloseCode)> ReceiveAsync(CancellationToken cancel) => await incoming.Reader.ReadAsync(cancel);

    public void Push(string json)
    {
        BytesReceived?.Invoke(Encoding.UTF8.GetByteCount(json));
        incoming.Writer.TryWrite((json, null));
    }
    public void PushBytes(int count) => BytesReceived?.Invoke(count);
    public void Close(int code) => incoming.Writer.TryWrite((null, code));
    public void Abort() => incoming.Writer.TryWrite((null, 1006));
    public void Dispose() { }

    public string[] SentTypes()
    {
        lock (Sent) return Sent.Select(text => System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("type").GetString()!).ToArray();
    }
}

public static class Wait
{
    // Frames arrive on the socket's thread in these tests (InlineDispatcher): a list may change while it is read.
    private static bool Safe(Func<bool> condition)
    {
        try
        {
            return condition();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static async Task Until(Func<bool> condition, int ms = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!Safe(condition))
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("condition not met");
            await Task.Delay(10);
        }
    }
}

public class SocketTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    [Fact]
    public async Task Hello_first_then_frames_that_waited_and_a_retry_after_a_drop()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Send(ClientFrames.Simple("chats-list")); // before welcome: waits
        socket.Start();
        await Wait.Until(() => sockets.Count == 1 && sockets[0].Sent.Count == 1);
        Assert.Equal("ws://localhost:8787/ws", sockets[0].Url!.ToString());
        Assert.Equal(["hello"], sockets[0].SentTypes());
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline && sockets[0].Sent.Count == 2);
        Assert.Equal(["hello", "chats-list"], sockets[0].SentTypes());

        sockets[0].Close(1006); // dropped: a new socket after the first backoff step (1 s)
        await Wait.Until(() => sockets.Count == 2, 4000);
        socket.Stop();
    }

    [Fact]
    public async Task A_dead_token_is_never_retried()
    {
        var made = 0;
        FakeSocket? last = null;
        var socket = new MimiSocket(() =>
        {
            made++;
            return last = new FakeSocket();
        }, () => ("https://mimi.example.com", "bad"), "1.0");
        var states = new List<SocketState>();
        socket.StateChanged += state =>
        {
            lock (states) states.Add(state);
        };
        socket.Start();
        await Wait.Until(() => last is not null);
        last!.Close(CloseCodes.InvalidToken);
        await Wait.Until(() => socket.State is SocketState.SignedOut);
        await Task.Delay(1500);
        Assert.Equal(1, made);
        socket.Wake(); // even waking up does not try a dead token again
        await Task.Delay(200);
        Assert.Equal(1, made);
    }

    [Fact]
    public async Task No_answer_to_pings_means_a_new_socket()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0", pingEvery: TimeSpan.FromMilliseconds(150));
        socket.Start();
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Push(Welcome);
        await Wait.Until(() => sockets[0].SentTypes().Contains("ping"), 2000);
        // Silence for longer than a ping + 5 s grace would take too long; a closed socket shows the same path.
        sockets[0].Close(1006);
        await Wait.Until(() => sockets.Count == 2, 4000);
        socket.Stop();
    }

    [Fact]
    public async Task A_priority_frame_goes_out_before_welcome_but_a_normal_one_waits()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Start();
        await Wait.Until(() => sockets.Count == 1 && sockets[0].SentTypes().SequenceEqual(["hello"]));
        await Task.Delay(100); // the loop sets "hello is out" right after the write

        // hello is out, welcome is not: a stop / permission answer must not wait behind it.
        socket.Send(ClientFrames.Abort(1), priority: true);
        await Wait.Until(() => sockets[0].SentTypes().Contains("abort"));
        // A permission answer jumps too, even without the flag (the tray answers through plain Send).
        socket.Send(ClientFrames.PermissionResponse("p1", true));
        await Wait.Until(() => sockets[0].SentTypes().Contains("permission-response"));

        socket.Send(ClientFrames.Simple("chats-list"));
        await Task.Delay(150);
        Assert.DoesNotContain("chats-list", sockets[0].SentTypes());

        sockets[0].Push(Welcome);
        await Wait.Until(() => sockets[0].SentTypes().Contains("chats-list"));
        socket.Stop();
    }

    [Fact]
    public async Task Withdraw_takes_a_frame_that_never_left_out_of_the_queue()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Start();
        await Wait.Until(() => sockets.Count == 1 && sockets[0].SentTypes().SequenceEqual(["hello"]));
        socket.Send(ClientFrames.Simple("chats-list"));
        Assert.Equal(1, socket.Withdraw(frame => frame.Contains("chats-list")));
        Assert.Equal(0, socket.Withdraw(frame => frame.Contains("chats-list")));
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        await Task.Delay(100);
        Assert.DoesNotContain("chats-list", sockets[0].SentTypes());
        socket.Stop();
    }

    [Fact]
    public async Task A_priority_frame_wakes_a_dead_socket_at_once_instead_of_the_backoff()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Start();
        // Two drops: the second retry wait is 2 s (1 s → 2 s), long enough to tell "at once" from it.
        foreach (var round in new[] { 1, 2 })
        {
            await Wait.Until(() => sockets.Count == round, 5000);
            sockets[round - 1].Push(Welcome);
            await Wait.Until(() => socket.IsOnline);
            sockets[round - 1].Close(1006);
            await Wait.Until(() => socket.State is SocketState.Offline);
        }
        var started = DateTime.UtcNow;
        socket.Send(ClientFrames.Abort(1), priority: true);
        await Wait.Until(() => sockets.Count == 3, 1500);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1.5));
        // The stop is at the head of the queue and goes right after hello, without a welcome.
        await Wait.Until(() => sockets[2].SentTypes().Contains("abort"), 3000);
        socket.Stop();
    }

    private static (MimiSocket Socket, List<FakeSocket> Made) Many()
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0", tickEvery: TimeSpan.FromMilliseconds(20))
        {
            UrgentAnswerWithin = TimeSpan.FromMilliseconds(300),
        };
        return (socket, sockets);
    }

    [Fact]
    public async Task A_stop_into_a_socket_that_died_without_a_close_goes_out_again_on_a_new_one_at_once()
    {
        var (socket, sockets) = Many();
        socket.Start();
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);

        // The link is gone but nobody said so: the write "works" and nothing ever comes back.
        var started = DateTime.UtcNow;
        socket.Send(ClientFrames.Abort(1), priority: true);
        await Wait.Until(() => sockets[0].SentTypes().Contains("abort"));
        // A ping follows the stop, so a live but quiet link would answer at once.
        await Wait.Until(() => sockets[0].SentTypes().SkipWhile(type => type != "abort").Contains("ping"));

        await Wait.Until(() => sockets.Count == 2, 2000);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2), "not the 30 s dead time, not the backoff");
        // The same stop, first after hello, before welcome.
        await Wait.Until(() => sockets[1].SentTypes().Length >= 2);
        Assert.Equal(["hello", "abort"], sockets[1].SentTypes().Take(2));
        socket.Stop();
    }

    [Fact]
    public async Task A_stop_that_any_byte_follows_keeps_the_socket()
    {
        var (socket, sockets) = Many();
        socket.Start();
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        socket.Send(CancelFrames.CancelSend(1, "w-1"), priority: true);
        await Wait.Until(() => sockets[0].SentTypes().Contains("cancel-send"));
        sockets[0].Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-1","state":"dropped"}""");
        await Task.Delay(700);
        Assert.Single(sockets);
        Assert.True(socket.IsOnline);
        socket.Stop();
    }

    [Fact]
    public async Task A_send_the_core_says_it_cancelled_is_not_tried_again()
    {
        var (socket, sockets) = Many();
        socket.Outbox.FirstBackoff = TimeSpan.FromMilliseconds(100);
        socket.Start();
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        socket.Send(ClientFrames.ChatSend(1, "hi", [], "w-9"));
        await Wait.Until(() => socket.Outbox.TryGet("w-9", out var entry) && entry.State == OutboxState.Sent);
        sockets[0].Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-9","state":"dropped"}""");
        await Wait.Until(() => !socket.Outbox.TryGet("w-9", out _));
        int Count()
        {
            lock (sockets[0].Sent) return sockets[0].Sent.Count(text => text.Contains("\"chat-send\""));
        }
        var before = Count();
        await Task.Delay(500);
        Assert.Equal(before, Count());
        socket.Stop();
    }

    // B3 (docs/review-wp12-windows-2026-12-10.md): with permessage-deflate on, the byte counts a
    // connection reports are after inflate — a 5 KB/s wire link then reads 20-40 KB/s and the
    // "slow network" line never shows. The speed reading must estimate wire bytes; liveness
    // (every chunk still counts, at its moment) must not change.

    private async Task<MimiSocket> FeedingAtInflatedSpeed(bool deflating)
    {
        var sockets = new List<FakeSocket>();
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Start();
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Deflating = deflating;
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        // 3,072 inflated bytes every 100 ms ≈ 30 KB/s as read after inflate, for long enough to judge.
        for (var i = 0; i < 24; i++)
        {
            sockets[0].PushBytes(3072);
            await Task.Delay(100);
        }
        return socket;
    }

    [Fact]
    public async Task A_deflated_link_reads_at_estimated_wire_speed_and_counts_as_slow()
    {
        using var socket = await FeedingAtInflatedSpeed(deflating: true);
        // ~30 KB/s inflated is ~6 KB/s on the wire at deflate's usual 5x: far under the 20 KB/s line.
        Assert.True(socket.SlowLink);
        Assert.InRange(socket.BytesPerSecond, 3 * 1024, 12 * 1024);
    }

    [Fact]
    public async Task A_plain_link_still_reads_at_face_value()
    {
        using var socket = await FeedingAtInflatedSpeed(deflating: false);
        Assert.False(socket.SlowLink);
        Assert.InRange(socket.BytesPerSecond, 20 * 1024, 40 * 1024);
    }

    // B5 (docs/review-wp12-windows-2026-12-10.md): the post-hello and post-welcome flushes lifted the
    // urgent queue first and wrote after — a write failure there lost the frame (and the rest behind
    // it) for good. What did not go out must be back at the head of its queue for the next socket,
    // and what did go out must not be sent again.

    [Fact]
    public async Task A_priority_frame_that_fails_after_hello_goes_out_on_the_next_socket()
    {
        var sockets = new List<FakeSocket>();
        var first = true;
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket();
            if (first)
            {
                first = false;
                fake.FailSendWhen = text => text.Contains("\"chatId\":2");
            }
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Send(ClientFrames.Abort(1), priority: true);
        socket.Send(ClientFrames.Abort(2), priority: true);
        socket.Start();
        // After hello: the first stop is out, the second breaks the socket.
        await Wait.Until(() => sockets.Count == 1 && sockets[0].SentTypes().Length >= 2);
        Assert.Equal(["hello", "abort"], sockets[0].SentTypes().Take(2));
        Assert.DoesNotContain(sockets[0].Sent, text => text.Contains("\"chatId\":2"));
        // On the next socket only the failed stop goes out (right after hello); the one that left is not repeated.
        await Wait.Until(() => sockets.Count == 2, 6000);
        await Wait.Until(() => sockets[1].SentTypes().Length >= 2, 6000);
        Assert.Equal(["hello", "abort"], sockets[1].SentTypes().Take(2));
        Assert.Contains("\"chatId\":2", sockets[1].Sent[1]);
        Assert.DoesNotContain(sockets[1].Sent, text => text.Contains("\"chatId\":1"));
        socket.Stop();
    }

    [Fact]
    public async Task A_priority_frame_that_fails_after_welcome_goes_out_on_the_next_socket()
    {
        var sockets = new List<FakeSocket>();
        var failAborts = true;
        var socket = new MimiSocket(() =>
        {
            var fake = new FakeSocket { FailSendWhen = text => failAborts && text.Contains("\"abort\"") };
            lock (sockets) sockets.Add(fake);
            return fake;
        }, () => ("http://localhost:8787", "tok"), "1.0");
        socket.Start();
        await Wait.Until(() => sockets.Count == 1 && sockets[0].SentTypes().SequenceEqual(["hello"]));
        await Task.Delay(100); // hello is out: a priority frame may be written now (and fails, so it stays queued)
        socket.Send(ClientFrames.Simple("chats-list"));
        socket.Send(ClientFrames.Abort(1), priority: true);
        await Task.Delay(200);
        // welcome: the flush writes the queued stop first — and breaks on it.
        sockets[0].Push(Welcome);
        await Wait.Until(() => socket.State is SocketState.Offline, 6000);
        failAborts = false;
        await Wait.Until(() => sockets.Count == 2, 6000);
        await Wait.Until(() => sockets[1].SentTypes().Length >= 2, 6000);
        Assert.Equal(["hello", "abort"], sockets[1].SentTypes().Take(2));
        int AbortCount()
        {
            var count = 0;
            foreach (var fake in sockets)
            {
                lock (fake.Sent) count += fake.Sent.Count(text => text.Contains("\"abort\""));
            }
            return count;
        }
        Assert.Equal(1, AbortCount());
        // The ordinary frame queued behind the stop was not written either: it follows the next welcome.
        sockets[1].Push(Welcome);
        await Wait.Until(() => sockets[1].SentTypes().Contains("chats-list"), 6000);
        socket.Stop();
    }
}

/// <summary>
/// The later posts of a test's UI thread: a fake clock. Nothing runs until the test advances time, so a test
/// sees exactly what one interval of streaming drew (and that nothing was drawn before it).
/// </summary>
public sealed class FakeClock
{
    private readonly List<(long Due, long Order, Action Action)> waiting = [];
    private long now;
    private long order;

    public void After(TimeSpan delay, Action action)
    {
        lock (waiting) waiting.Add((now + (long)delay.TotalMilliseconds, ++order, action));
    }

    /// <summary>Moves time on and returns what came due, oldest first, for the caller to run.</summary>
    public IReadOnlyList<Action> Advance(TimeSpan by)
    {
        lock (waiting)
        {
            now += (long)by.TotalMilliseconds;
            var due = waiting.Where(entry => entry.Due <= now).OrderBy(entry => entry.Due).ThenBy(entry => entry.Order).ToList();
            foreach (var entry in due) waiting.Remove(entry);
            return due.Select(entry => entry.Action).ToList();
        }
    }
}

/// <summary>
/// The UI thread of a test: what the socket posts waits in a queue until the test thread pumps it, so the
/// view models only ever run on one thread (as on WinUI's dispatcher). Keeps what a handler threw.
/// </summary>
public sealed class QueueDispatcher : IUiDispatcher
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> queue = new();
    private readonly FakeClock clock = new();
    public List<Exception> Errors { get; } = [];

    /// <summary>How much work waits for the next <see cref="Pump"/>.</summary>
    public int Count => queue.Count;

    public void Post(Action action) => queue.Enqueue(action);
    public void PostNext(Action action) => queue.Enqueue(action);
    public void PostAfter(TimeSpan delay, Action action) => clock.After(delay, action);

    /// <summary>Moves the fake clock: what came due waits for the next <see cref="Pump"/>, in due order.</summary>
    public void Advance(TimeSpan by)
    {
        foreach (var action in clock.Advance(by)) queue.Enqueue(action);
    }

    public void Pump()
    {
        while (queue.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                Errors.Add(error);
            }
        }
    }
}

/// <summary>
/// The app's dispatcher (WinUiDispatcher, App.xaml.cs): a Post made on the UI thread runs at once,
/// anything else waits for the pump. The review's B1 hides behind QueueDispatcher above: with it the
/// outbox's "sent" always reaches the view model after <c>Send</c> returns, on WinUI it lands inside it.
/// The test says which calls are on the UI thread with <see cref="OnUi"/> (the harness's thread flag).
/// </summary>
public sealed class InlineUiDispatcher : IUiDispatcher
{
    [ThreadStatic] private static bool onUi;

    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> queue = new();
    private readonly FakeClock clock = new();
    public List<Exception> Errors { get; } = [];

    public void Post(Action action)
    {
        if (onUi) Run(action);
        else queue.Enqueue(action);
    }

    /// <summary>Like the app's dispatcher: never inline, even on the UI thread.</summary>
    public void PostNext(Action action) => queue.Enqueue(action);

    public void PostAfter(TimeSpan delay, Action action) => clock.After(delay, action);

    /// <summary>Moves the fake clock: what came due waits for the next <see cref="Pump"/>.</summary>
    public void Advance(TimeSpan by)
    {
        foreach (var action in clock.Advance(by)) queue.Enqueue(action);
    }

    public void Pump() => OnUi(() =>
    {
        while (queue.TryDequeue(out var action)) Run(action);
    });

    /// <summary>Runs <paramref name="action"/> as the UI thread: posts made inside it execute inline.</summary>
    public void OnUi(Action action)
    {
        var was = onUi;
        onUi = true;
        try
        {
            action();
        }
        finally
        {
            onUi = was;
        }
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Errors.Add(error);
        }
    }
}

public class ChatViewModelTests
{
    private readonly QueueDispatcher ui = new();
    private InlineUiDispatcher? inline;

    private Task Until(Func<bool> condition) => Wait.Until(() =>
    {
        ui.Pump();
        inline?.Pump();
        if (condition()) return true;
        // One interval on: a held batch of streamed words is drawn.
        ui.Advance(TimeSpan.FromMilliseconds(33));
        inline?.Advance(TimeSpan.FromMilliseconds(33));
        ui.Pump();
        inline?.Pump();
        return condition();
    });

    private async Task<(MimiSession Session, FakeSocket Socket)> Online()
    {
        FakeSocket? fake = null;
        var session = new MimiSession(new HttpClient(), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => fake is not null);
        fake!.Push("""{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""");
        await Until(() => session.State is SocketState.Online);
        return (session, fake);
    }

    /// <summary>Online on the WinUI-style dispatcher; every socket made is listed in creation order.</summary>
    private async Task<(MimiSession Session, List<FakeSocket> Sockets)> OnlineInline()
    {
        inline = new InlineUiDispatcher();
        var sockets = new List<FakeSocket>();
        var session = new MimiSession(new HttpClient(), inline, "1.0", () =>
        {
            var fake = new FakeSocket();
            lock (sockets) sockets.Add(fake);
            return fake;
        });
        session.Begin("http://localhost:8787", "tok", "", gateway: false, coreApi: 1);
        await Wait.Until(() => sockets.Count == 1);
        sockets[0].Push("""{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""");
        await Until(() => session.State is SocketState.Online);
        return (session, sockets);
    }

    [Fact]
    public async Task Sending_shows_a_pending_bubble_then_the_streamed_answer_then_the_stored_one()
    {
        var (session, socket) = await Online();
        var list = new ChatListViewModel(session);
        var chat = new ChatViewModel(session);
        socket.Push("""{"type":"chats","chats":[{"id":1,"kind":"direct","title":"","agents":["mimi"],"lastMessageAt":"2026-11-02T11:00:32.174Z","preview":"**สวัสดี**","unread":true}]}""");
        await Until(() => list.Rows.Count == 1);
        Assert.Equal("มิมิ", list.Rows[0].Title);
        Assert.Equal("สวัสดี", list.Rows[0].Preview);
        Assert.True(list.Rows[0].Unread);

        chat.Open(1);
        Assert.Contains("chat-open", socket.SentTypes());
        Assert.Contains("presence", socket.SentTypes());
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false,"live":null}""");
        await Until(() => chat.Timeline.Loaded);
        Assert.Equal("มิมิ", chat.Title);

        var sounds = new List<string>();
        chat.Sound += sounds.Add;
        chat.Draft = "  สวัสดี  ";
        Assert.True(chat.CanSend);
        chat.Send();
        Assert.Equal("", chat.Draft);
        var pending = Assert.IsType<PendingItem>(Assert.Single(chat.Items));
        Assert.Equal("สวัสดี", pending.Text);
        var sent = socket.Sent.Last(text => text.Contains("chat-send"));
        var clientId = System.Text.Json.JsonDocument.Parse(sent).RootElement.GetProperty("clientId").GetString();

        socket.Push("""{"type":"busy","chatId":1}""");
        socket.Push($$$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{"id":1,"role":"user","agent":"","text":"สวัสดี","createdAt":"2026-11-02T11:00:31Z","clientId":"{{{clientId}}}"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"สวัสดี"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"ค่ะ"}}""");
        await Until(() => ui.Errors.Count > 0 || chat.Items.OfType<LiveItem>().Any(item => item.Parts.OfType<string>().Any(text => text == "สวัสดีค่ะ")));
        ui.Pump();
        Assert.True(ui.Errors.Count == 0, string.Join("\n---\n", ui.Errors));
        Assert.True(chat.Busy);
        Assert.IsType<MessageItem>(chat.Items[0]);
        Assert.Equal("มิมิ", chat.Items.OfType<LiveItem>().Single().Who);

        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"สวัสดีค่ะ","speech":{"emotion":"ยินดี"}}}""");
        socket.Push("""{"type":"chat-turn-messages","chatId":1,"sessionId":1,"afterId":1,"messages":[{"id":2,"role":"assistant","agent":"mimi","text":"สวัสดีค่ะ","speech":{"emotion":"ยินดี"},"createdAt":"2026-11-02T11:00:32Z"}]}""");
        socket.Push("""{"type":"busy","chatId":1,"done":true}""");
        await Until(() => !chat.Busy);
        Assert.Equal(["m:1", "m:2"], chat.Items.Select(item => item.Key));
        var answer = Assert.IsType<MessageItem>(chat.Items[1]);
        Assert.Equal("สวัสดีค่ะ", answer.Text);
        Assert.Equal("ยินดี", answer.Mood);
        Assert.Equal(["sent", "done"], sounds);
        session.End();
    }

    [Fact]
    public async Task A_streaming_answer_on_a_slow_link_keeps_the_answer_line_and_hides_the_rate()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        // ~12 KB/s over 2.5 s: under the 20 KB/s line, so the slow-link note is on.
        for (var i = 0; i < 10; i++)
        {
            socket.PushBytes(3072);
            await Task.Delay(250);
        }
        Assert.True(session.SlowLink);
        Assert.Contains("กำลังตอบ", chat.Status);
        Assert.DoesNotContain("เครือข่ายช้า", chat.Status);
        session.End();
    }

    [Fact]
    public async Task A_permission_card_is_answered_over_the_socket()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"permission-request","request":{"id":"p1","agent":"mimi","tool":"write_file","risk":"write","input":{"path":"a.txt"},"summary":"เขียนไฟล์ a.txt","timeoutMs":900000,"noGrant":true}}}""");
        await Until(() => chat.Items.OfType<PermissionItem>().Any());
        var card = chat.Items.OfType<PermissionItem>().Single();
        Assert.False(card.CanGrant);
        Assert.Contains("a.txt", card.Detail);
        chat.Answer("p1", true);
        Assert.Contains(socket.Sent, text => text == """{"type":"permission-response","requestId":"p1","allow":true,"scope":"once"}""");
        socket.Push("""{"type":"permission-resolved","requestId":"p1","decision":{"allow":true}}""");
        await Until(() => !chat.Items.OfType<PermissionItem>().Any());
        session.End();
    }

    [Fact]
    public async Task A_new_chat_with_an_agent_opens_once_the_core_made_it()
    {
        var (session, socket) = await Online();
        var list = new ChatListViewModel(session);
        long? opened = null;
        list.OpenRequested += id => opened = id;
        socket.Push("""{"type":"agents","agents":[{"name":"mimi","displayName":"มิมิ","description":"เลขา"}]}""");
        await Until(() => list.Agents.Count == 1);
        list.NewChat("mimi");
        Assert.Contains(socket.Sent, text => text == """{"type":"chat-create","kind":"direct","agents":["mimi"]}""");
        socket.Push("""{"type":"chat-history","chat":{"id":7,"kind":"direct","agents":["mimi"]},"session":null,"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => opened == 7);
        session.End();
    }

    [Fact]
    public void The_pending_line_says_what_the_core_is_doing_with_the_message()
    {
        // app.js setPendingStatus: sending, then answering, and while busy the audio is
        // transcribed and the pictures are looked at.
        Assert.Equal("กำลังส่ง…", ChatViewModel.PendingStatusOf(busy: false, transcribing: false, viewing: false, null, null));
        Assert.Equal("กำลังตอบ…", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: false, null, null));
        Assert.Equal("กำลังตอบ…", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: false, ["file"], null));
        Assert.Equal("กำลังถอดเสียง…", ChatViewModel.PendingStatusOf(busy: true, transcribing: true, viewing: false, ["audio"], null));
        Assert.Equal("AI กำลังดูรูป…", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: true, ["image"], null));
        Assert.Equal("AI กำลังดูรูป…", ChatViewModel.PendingStatusOf(busy: true, transcribing: true, viewing: true, ["image"], null));
        // The chat's own agent looks at the pictures, never the app's name (owner, 2026-12-21).
        Assert.Equal("Eva กำลังดูรูป…", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: true, ["image"], null, agent: "Eva"));
        Assert.Equal("ส่งไม่ได้", ChatViewModel.PendingStatusOf(busy: false, transcribing: false, viewing: false, null, "ส่งไม่ได้"));
        // Ctrl+Enter ระหว่างตอบ: เข้าคิวรอคำตอบปัจจุบันจบ ไม่ใช่กำลังส่งหรือกำลังตอบ
        Assert.Equal("อยู่ในคิว รอคำตอบนี้จบ…", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: false, null, null, queued: true));
        // The outbox is trying again: that line wins over "answering".
        Assert.Equal("retry 2/8", ChatViewModel.PendingStatusOf(busy: true, transcribing: false, viewing: false, null, null, retrying: "retry 2/8"));
    }

    [Fact]
    public async Task Sending_while_the_answer_streams_interrupts_it_and_ctrl_sends_queued()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);

        // คำตอบกำลังมา: Ctrl+Enter ส่งแล้วสั่งหยุดทันที (chat-send ก่อน abort เพื่อให้ turn ใหม่รออยู่ในคิวแล้ว)
        socket.Push("""{"type":"busy","chatId":1}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        await Until(() => chat.Busy);
        chat.Draft = "แทรกหน่อย";
        chat.Send(queued: false);
        // The stop goes out only once the message itself is on the wire (the outbox event lands on the UI queue).
        ui.Pump();
        var order = socket.SentTypes().ToList();
        Assert.True(order.IndexOf("chat-send") < order.LastIndexOf("abort"), "chat-send ต้องไปก่อน abort");
        Assert.Equal("กำลังตอบ…", chat.Items.OfType<PendingItem>().Single().Status);

        // คำตอบที่ถูกหยุดจบลง แล้ว turn ของเราเริ่ม: Enter (และปุ่มส่ง) ตอน busy เป็นการเข้าคิว — ไม่มี abort เพิ่ม
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        socket.Push("""{"type":"chat-turn-messages","chatId":1,"sessionId":1,"messages":[]}""");
        socket.Push("""{"type":"busy","chatId":1,"done":true}""");
        await Until(() => !chat.Busy);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        var aborts = socket.Sent.Count(text => text.Contains("abort"));
        chat.Draft = "ต่อคิวนะ";
        chat.Send();
        Assert.Equal(aborts, socket.Sent.Count(text => text.Contains("abort")));
        var queued = chat.Items.OfType<PendingItem>().Single(item => item.Text == "ต่อคิวนะ");
        Assert.Equal("อยู่ในคิว รอคำตอบนี้จบ…", queued.Status);
        session.End();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void Enter_queues_unless_somebody_chose_the_other_way(string? stored, bool swapped) =>
        Assert.Equal(swapped, ChatViewModel.SwapsKeys(stored));

    [Fact]
    public async Task A_message_of_line_breaks_before_a_tool_call_has_no_text()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[{"id":7,"role":"assistant","agent":"mimi","text":"\n\n","tools":[{"name":"web_search","summary":"x"}],"createdAt":"2026-12-23T03:34:00Z"},{"id":8,"role":"assistant","agent":"mimi","text":"คำตอบ","createdAt":"2026-12-23T03:35:00Z"}],"hasMore":false}""");
        await Until(() => chat.Items.OfType<MessageItem>().Count() == 2);
        Assert.Equal([(7L, false), (8L, true)], chat.Items.OfType<MessageItem>().Select(item => (item.Id, item.HasText)));
        session.End();
    }

    [Fact]
    public async Task A_pending_bubble_survives_reloading_the_same_chat()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "ยังไม่ถึงไหน";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().Key;

        // กลับไป session ล่าสุด/เปิดแชทเดิมใหม่: ข้อความที่ยังไม่ถูก echo ต้องยังอยู่บนจอ
        chat.BackToLatest();
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Items.OfType<PendingItem>().Any());
        Assert.Equal(clientId, chat.Items.OfType<PendingItem>().Single().Key);
        session.End();
    }

    [Fact]
    public async Task The_character_level_shows_really_only_the_two_newest_message_blocks()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""
{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[
            {"id":1,"role":"user","text":"หนึ่ง","createdAt":"x"},
            {"id":2,"role":"assistant","agent":"mimi","text":"ตอบหนึ่ง","createdAt":"x"},
            {"id":3,"role":"user","text":"สอง","createdAt":"x"},
            {"id":4,"role":"assistant","agent":"mimi","text":"ตอบสอง","createdAt":"x"},
            {"id":5,"role":"user","text":"สาม","createdAt":"x"},
            {"id":6,"role":"assistant","agent":"mimi","text":"ตอบสาม","createdAt":"x"}],"hasMore":false}
""");
        await Until(() => chat.Timeline.Loaded);
        Assert.Equal(new long[] { 1L, 2L, 3L, 4L, 5L, 6L }, chat.Items.OfType<MessageItem>().Select(item => item.Id));

        chat.BubbleLevel = 1;
        Assert.Equal(new long[] { 5L, 6L }, chat.Items.OfType<MessageItem>().Select(item => item.Id));

        chat.BubbleLevel = 2;
        Assert.Equal(6, chat.Items.Count);

        chat.BubbleLevel = 0;
        Assert.Empty(chat.Items);
        session.End();
    }

    [Fact]
    public async Task The_two_newest_blocks_do_not_count_a_message_that_is_only_tool_lines()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        // The agent's last stored message is tool lines only: with the prompt hidden it draws nothing, so counting it
        // used to leave a single bubble on the character screen.
        socket.Push("""
{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[
            {"id":1,"role":"user","text":"หนึ่ง","createdAt":"x"},
            {"id":2,"role":"assistant","agent":"mimi","text":"ตอบหนึ่ง","createdAt":"x"},
            {"id":3,"role":"user","text":"สอง","createdAt":"x"},
            {"id":4,"role":"assistant","agent":"mimi","text":"","tools":[{"name":"web_search","summary":"ข่าว"}],"createdAt":"x"}],"hasMore":false}
""");
        await Until(() => chat.Timeline.Loaded);

        chat.BubbleLevel = 1;
        Assert.Equal(new long[] { 2L, 3L }, chat.Items.OfType<MessageItem>().Select(item => item.Id));
        session.End();
    }

    [Fact]
    public async Task Ask_does_not_time_out_while_the_core_is_still_sending()
    {
        var (session, socket) = await Online();
        var asked = session.Ask(ClientFrames.Simple("settings-get"), "settings", "settings-get", timeout: TimeSpan.FromMilliseconds(200));
        // Bytes keep coming (a big frame over a slow link): the wait is extended, not cut.
        for (var i = 0; i < 12; i++)
        {
            socket.PushBytes(256);
            await Task.Delay(50);
            ui.Pump();
        }
        Assert.False(asked.IsCompleted);
        socket.Push("""{"type":"settings","settings":{}}""");
        await Until(() => asked.IsCompleted);
        await asked;
        session.End();
    }

    [Fact]
    public async Task Ask_gives_up_after_a_quiet_timeout()
    {
        var (session, socket) = await Online();
        var asked = session.Ask(ClientFrames.Simple("settings-get"), "settings", "settings-get", timeout: TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAsync<TimeoutException>(() => asked);
        session.End();
    }

    // B2 (docs/review-wp12-windows-2026-12-10.md): the wait counted every byte, pongs included, and
    // the core pings us every 25 s — so an answer that never came also never timed out.

    [Fact]
    public async Task Ask_times_out_even_when_pongs_keep_coming()
    {
        var (session, socket) = await Online();
        var asked = session.Ask(ClientFrames.Simple("settings-get"), "settings", "settings-get", timeout: TimeSpan.FromMilliseconds(500));
        var pongs = Task.Run(async () =>
        {
            while (!asked.IsCompleted)
            {
                socket.Push("""{"type":"pong"}""");
                await Task.Delay(100);
            }
        });
        var winner = await Task.WhenAny(asked, Task.Delay(3000));
        Assert.Same(asked, winner);
        await Assert.ThrowsAsync<TimeoutException>(() => asked);
        await pongs;
        session.End();
    }

    [Fact]
    public async Task Ask_has_a_total_cap_even_while_bytes_keep_arriving()
    {
        var (session, socket) = await Online();
        var asked = session.Ask(ClientFrames.Simple("settings-get"), "settings", "settings-get", timeout: TimeSpan.FromMilliseconds(200));
        var flowing = Task.Run(async () =>
        {
            while (!asked.IsCompleted)
            {
                socket.PushBytes(4096);
                await Task.Delay(50);
            }
        });
        var winner = await Task.WhenAny(asked, Task.Delay(3000));
        Assert.Same(asked, winner);
        await Assert.ThrowsAsync<TimeoutException>(() => asked);
        await flowing;
        session.End();
    }

    [Fact]
    public async Task A_failed_pending_can_be_sent_again_under_the_same_id_or_taken_back()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "again";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;

        session.Outbox.Fail(clientId, "no link");
        await Until(() => chat.Items.OfType<PendingItem>().Single().HasFailed);
        chat.RetryPending(clientId);
        await Until(() => socket.Sent.Count(text => text.Contains("chat-send") && text.Contains(clientId)) == 2);
        Assert.True(session.Outbox.TryGet(clientId, out var entry));
        Assert.True(entry.State is OutboxState.Queued or OutboxState.Sent);

        chat.DiscardPending(clientId);
        Assert.False(session.Outbox.TryGet(clientId, out _));
        Assert.Equal("again", chat.Draft);
        session.End();
    }

    [Fact]
    public async Task Cancelling_a_message_still_only_here_sends_nothing_and_gives_it_back()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        session.Socket.Stop(); // no socket: the message cannot leave this machine
        chat.Draft = "ยังไม่ส่ง";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;
        var sent = socket.Sent.Count;

        chat.CancelPending(clientId);

        Assert.Equal(sent, socket.Sent.Count);
        Assert.False(session.Outbox.TryGet(clientId, out _));
        Assert.Equal("ยังไม่ส่ง", chat.Draft);
        session.End();
    }

    [Fact]
    public async Task Cancelling_a_message_that_left_stops_its_retries_and_gives_it_back()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "ออกไปแล้ว";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;
        await Wait.Until(() => session.Outbox.TryGet(clientId, out var entry) && entry.FirstSent is not null);

        chat.CancelPending(clientId);

        Assert.False(session.Outbox.TryGet(clientId, out _));
        Assert.Equal("ออกไปแล้ว", chat.Draft);
        // It left already: the core is told to drop or abort this one message.
        var cancel = socket.Sent.Last(text => text.Contains("cancel-send"));
        Assert.Contains(clientId, cancel);
        Assert.Contains("\"chatId\":1", cancel);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(cancel) < 100);
        Assert.True(chat.Stopping);
        var sent = socket.Sent.Count(text => text.Contains(clientId));
        await Task.Delay(300);
        Assert.Equal(sent, socket.Sent.Count(text => text.Contains(clientId)));

        // The core's answer ends the "stopping" line.
        socket.Push($$$"""{"type":"chat-cancelled","chatId":1,"clientId":"{{{clientId}}}","state":"dropped"}""");
        await Until(() => !chat.Stopping);
        session.End();
    }

    [Fact]
    public async Task A_core_that_does_not_know_cancel_send_does_not_turn_it_into_an_error()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "ออกไปแล้ว";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;
        await Wait.Until(() => session.Outbox.TryGet(clientId, out var entry) && entry.FirstSent is not null);
        chat.CancelPending(clientId);
        Assert.True(chat.Stopping);
        // An older core answers an unknown frame with E-PROTOCOL; that must not become a red note.
        socket.Push("""{"type":"error","message":"Unknown message type","code":"E-PROTOCOL","requestType":"cancel-send"}""");
        await Until(() => !chat.Stopping);
        Assert.DoesNotContain(chat.Items.OfType<NoteItem>(), note => note.Bad);
        session.End();
    }

    [Fact]
    public async Task The_stop_line_shows_at_once_and_clears_when_the_turn_finishes()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);

        chat.Stop();
        Assert.True(chat.Stopping);
        Assert.Equal("กำลังหยุด…", chat.Status);
        Assert.Contains("abort", socket.SentTypes());

        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        await Until(() => !chat.Stopping);
        session.End();
    }

    [Fact]
    public async Task Esc_takes_the_newest_pending_back_before_stopping_the_turn()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        chat.Draft = "หนึ่ง";
        chat.Send();
        chat.Draft = "สอง";
        chat.Send();
        var newest = chat.Timeline.PendingList[^1].ClientId;

        chat.CancelLatestPending();
        Assert.DoesNotContain(newest, chat.Timeline.PendingList.Select(item => item.ClientId));
        Assert.DoesNotContain("abort", socket.SentTypes());

        chat.CancelLatestPending();
        Assert.Empty(chat.Timeline.PendingList);
        chat.Stop();
        Assert.Contains("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task An_inserted_message_stops_the_old_turn_only_while_it_still_goes_out()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;
        // The running turn's message is not known: the stop waits for the insert to leave, but shows now.
        Assert.True(chat.Stopping);

        // Taken back before the outbox's "sent" reaches the UI: the old turn is not stopped for nothing.
        chat.CancelPending(clientId);
        ui.Pump();
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task An_insert_taken_back_before_it_ever_left_stops_nothing_and_says_nothing()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        session.Socket.Stop(); // the link is gone: the insert stays on this machine
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        Assert.True(chat.Stopping);
        chat.CancelPending(chat.Timeline.PendingList.Single().ClientId);
        Assert.False(chat.Stopping);
        Assert.DoesNotContain("abort", socket.SentTypes());
        Assert.DoesNotContain("cancel-send", socket.SentTypes());
        session.End();
    }

    [Fact]
    public void A_stop_for_an_old_turn_never_hits_a_new_one()
    {
        Assert.True(ChatViewModel.ShouldAbort(intended: 4, current: 4, busy: true));
        Assert.False(ChatViewModel.ShouldAbort(intended: 4, current: 5, busy: true));
        Assert.False(ChatViewModel.ShouldAbort(intended: 4, current: 4, busy: false));
    }

    // B1 (docs/review-wp12-windows-2026-12-10.md): on the real app the outbox's "sent" lands inline
    // inside Send (WinUiDispatcher runs a post at once on the UI thread), before the old code had
    // even registered the abort — so an insert whose running turn's clientId is still unknown
    // never stopped that turn at all.

    [Fact]
    public async Task An_insert_with_no_known_client_id_aborts_at_once_even_when_posts_run_inline()
    {
        var (session, sockets) = await OnlineInline();
        var socket = sockets[0];
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        // The turn runs, but no run-start and no queue snapshot reached us: its clientId is unknown.
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        chat.Draft = "แทรก";
        inline!.OnUi(() => chat.Send(queued: false));
        Assert.True(chat.Stopping);
        // No pump: on WinUI the "sent" is delivered inside Send itself, so the abort must follow the
        // chat-send out of that same call, not wait for an ack that may be a minute away on a slow link.
        await Wait.Until(() => socket.SentTypes().Contains("abort"), 2000);
        var types = socket.SentTypes().ToList();
        Assert.True(types.IndexOf("chat-send") < types.LastIndexOf("abort"), "chat-send ต้องไปก่อน abort");
        Assert.DoesNotContain("cancel-send", types);
        Assert.Empty(inline.Errors);
        // Bytes keep arriving, so the outbox's clock re-reports the same send as still out ("still
        // moving" — the heartbeat Tick does this): the stop must not go out a second time, by then
        // it could hit the new message's own turn.
        socket.PushBytes(4096);
        session.Outbox.Tick(DateTimeOffset.UtcNow.AddSeconds(2), DateTimeOffset.UtcNow.AddSeconds(2));
        inline.Pump();
        Assert.Single(socket.SentTypes(), type => type == "abort");
        session.End();
    }

    [Fact]
    public async Task A_run_start_that_arrives_after_the_insert_was_typed_does_not_drop_the_stop()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        Assert.True(chat.Stopping);
        // The run-start of the turn that was already running reaches us only now (a slow link): it is
        // that same turn starting on our screen, not a new turn — the stop and its line must survive it.
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        await Until(() => chat.Timeline.Live is not null);
        Assert.True(chat.Stopping);
        await Until(() => socket.SentTypes().Contains("abort"));
        var types = socket.SentTypes().ToList();
        Assert.True(types.IndexOf("chat-send") < types.LastIndexOf("abort"), "chat-send ต้องไปก่อน abort");
        session.End();
    }

    [Fact]
    public async Task A_stop_armed_for_a_turn_that_ended_never_hits_the_next_turn()
    {
        var (session, sockets) = await OnlineInline();
        var socket = sockets[0];
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        // The link drops: the insert is typed over the running turn but cannot leave yet, so the abort
        // stays armed instead of going out.
        socket.Close(1006);
        await Until(() => session.State is SocketState.Offline);
        chat.Draft = "แทรก";
        inline!.OnUi(() => chat.Send(queued: false));
        Assert.True(chat.Stopping);
        await Wait.Until(() => sockets.Count == 2, 6000);
        var next = sockets[1];
        // Before the new socket is welcomed, the old turn's end and the next turn's start reach us:
        // the armed stop now belongs to a turn that is over.
        next.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"จบ"}}""");
        next.Push("""{"type":"busy","chatId":1,"done":true}""");
        next.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        next.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Timeline.Live is { Finished: false });
        Assert.False(chat.Stopping);
        // Reconnect completes: the insert finally leaves and its "sent" looks at the armed stop —
        // the turn now running is the next one, so nothing may be sent against it.
        next.Push("""{"type":"welcome","agents":[{"name":"mimi","displayName":"มิมิ"}],"defaultAgent":"mimi","busyChats":[1],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""");
        await Wait.Until(() => next.SentTypes().Contains("chat-send"), 6000);
        await Task.Delay(300);
        inline.Pump();
        Assert.DoesNotContain("abort", socket.SentTypes());
        Assert.DoesNotContain("abort", next.SentTypes());
        Assert.Empty(inline.Errors);
        session.End();
    }

    // ข้อ 21 ของรีวิว (เทสต์ที่ขาด ไม่ใช่บั๊ก): ack ซ้ำ — chat-ack แล้ว echo แล้ว chat-ack/clientId เดิมอีกรอบ
    // ต้องจบที่ข้อความเดียว แถว pending หายครั้งเดียว และไม่มีการส่งซ้ำ

    [Fact]
    public async Task A_repeated_ack_and_echo_show_the_message_once_and_resend_nothing()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "สวัสดี";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;

        // ack อย่างเดียว: outbox จบ แต่แถว pending ยังอยู่จนข้อความถูกเก็บ (echo มาถึง)
        socket.Push($$"""{"type":"chat-ack","chatId":1,"clientId":"{{clientId}}"}""");
        await Until(() => !session.Outbox.TryGet(clientId, out _));
        Assert.Single(chat.Items.OfType<PendingItem>());

        var echo = $$$"""{"type":"chat-message","chatId":1,"sessionId":1,"message":{"id":1,"role":"user","agent":"","text":"สวัสดี","createdAt":"2026-11-02T11:00:31Z","clientId":"{{{clientId}}}"}}""";
        socket.Push(echo);
        await Until(() => chat.Items.OfType<MessageItem>().Any(item => item.Id == 1));
        Assert.Empty(chat.Items.OfType<PendingItem>());

        // ack ซ้ำของ clientId เดียวกัน (และเผื่อ core ส่ง echo ซ้ำ): สถานะต้องไม่แปลกและไม่เพิ่มแถว
        socket.Push($$"""{"type":"chat-ack","chatId":1,"clientId":"{{clientId}}"}""");
        socket.Push(echo);
        await Task.Delay(200);
        ui.Pump();
        session.Socket.Pump();
        await Task.Delay(200);
        ui.Pump();
        Assert.Equal(1, chat.Timeline.MessageList.Count(message => message.Id == 1));
        Assert.Empty(chat.Items.OfType<PendingItem>());
        Assert.DoesNotContain(chat.Items.OfType<NoteItem>(), note => note.Bad);
        Assert.Equal(1, socket.Sent.Count(text => text.Contains("\"chat-send\"") && text.Contains(clientId)));
        Assert.False(session.Outbox.TryGet(clientId, out _));
        Assert.Empty(ui.Errors);
        session.End();
    }

    // ข้อ 21: ปิดแอประหว่างที่ข้อความยังอยู่ในคิว — ไม่มีเทสต์และไม่มีการเตือน (ดู HANDOFF รอบนี้ให้เจ้าของตัดสิน)
    // พฤติกรรมจริงที่บันทึกไว้ตรงนี้: End/Stop ล้าง outbox ข้อความนั้นไม่ถูกส่งอีกเลย แต่แถวบนจอยังอยู่พร้อมคำพูด
    // โดยไม่มีอะไรบอกว่าคำพูดนั้นจะไม่ไปถึง core (สำเนาเดียวที่เหลือคือแถวนั้นและความจำในเซสชัน)

    [Fact]
    public async Task Closing_with_a_message_still_queued_drops_the_send_and_keeps_only_the_bubble()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "ยังไม่ถึง core";
        chat.Send();
        var clientId = chat.Items.OfType<PendingItem>().Single().ClientId;
        await Wait.Until(() => session.Outbox.TryGet(clientId, out var entry) && entry.FirstSent is not null);
        var sentCount = socket.Sent.Count(text => text.Contains("\"chat-send\""));

        // ทางปิดแอป: App.Quit → session.End → Socket.Stop → outbox.Clear()
        session.End();
        ui.Pump();

        Assert.False(session.Outbox.TryGet(clientId, out _));
        Assert.Empty(session.Outbox.Entries);
        // ไม่มีคำเตือนและไม่มีการคืนคำลงกล่อง: แถวยังอยู่บนจอเหมือนกำลังส่ง ทั้งที่ไม่มีใครส่งมันอีกแล้ว
        var bubble = Assert.Single(chat.Items.OfType<PendingItem>());
        Assert.Equal("ยังไม่ถึง core", bubble.Text);
        await Task.Delay(300);
        ui.Pump();
        Assert.Equal(sentCount, socket.Sent.Count(text => text.Contains("\"chat-send\"")));
        session.Dispose();
    }

    private const string RunningOld = """{"type":"queue","items":[{"id":5,"chatId":1,"status":"running","text":"เดิม","attachments":0,"sent":true,"clientId":"w-old"}]}""";
    private const string OldCore = """{"type":"error","message":"Unknown message type","code":"E-PROTOCOL","requestType":"cancel-send"}""";

    private async Task<(MimiSession Session, FakeSocket Socket, ChatViewModel Chat)> Answering(bool queue = true)
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        if (queue) socket.Push(RunningOld);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        return (session, socket, chat);
    }

    private static string[] Cancels(FakeSocket socket)
    {
        lock (socket.Sent) return socket.Sent.Where(text => text.Contains("\"cancel-send\"")).ToArray();
    }

    [Fact]
    public async Task An_inserted_message_stops_exactly_the_running_turn_by_its_client_id_never_the_whole_chat()
    {
        var (session, socket, chat) = await Answering();
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        var mine = chat.Timeline.PendingList.Single().ClientId;
        await Until(() => Cancels(socket).Length == 1);
        // cancel-send of the turn that was running: a late frame cannot stop the new message's turn.
        Assert.Equal($$"""{"type":"cancel-send","chatId":1,"clientId":"w-old"}""", Cancels(socket)[0]);
        Assert.True(chat.Stopping);
        // The new message itself is not cancelled and goes out.
        await Until(() => socket.SentTypes().Contains("chat-send"));
        Assert.DoesNotContain(Cancels(socket), text => text.Contains(mine));
        await Task.Delay(200);
        ui.Pump();
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task An_insert_goes_first_and_carries_the_stop_when_the_core_can_do_both()
    {
        var (session, socket, chat) = await Answering();
        session.Api.ServerCaps = new HashSet<string> { ClientHello.SendFirst };
        chat.Draft = "ต่อคิว";
        chat.Send(queued: true);
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        await Until(() => socket.SentTypes().Count(type => type == "chat-send") == 2);
        string[] sends;
        lock (socket.Sent) sends = socket.Sent.Where(text => text.Contains("\"chat-send\"")).ToArray();
        Assert.DoesNotContain("\"first\"", sends[0]);
        Assert.Contains("\"first\":true", sends[1]);
        Assert.Contains("\"stops\":\"w-old\"", sends[1]);
        Assert.True(chat.Stopping);
        Assert.Empty(Cancels(socket));
        Assert.DoesNotContain("abort", socket.SentTypes());

        socket.Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-old","state":"aborted"}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        await Until(() => !chat.Stopping);
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task A_queued_message_is_drawn_after_the_answer_it_waits_for()
    {
        var (session, socket, chat) = await Answering();
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"text-delta","text":"กำลังเล่า"}}""");
        await Until(() => chat.Items.OfType<LiveItem>().Any());
        chat.Draft = "ต่อคิว";
        chat.Send(queued: true);
        Assert.IsType<PendingItem>(chat.Items[^1]);
        chat.Draft = "แทรก";
        chat.Send(queued: false);
        var rows = chat.Items.Where(row => row is LiveItem or PendingItem).Select(row => row is PendingItem sent ? sent.Text : "live").ToArray();
        Assert.Equal(["แทรก", "live", "ต่อคิว"], rows);
        session.End();
    }

    [Fact]
    public async Task Queued_while_answering_stops_nothing()
    {
        var (session, socket, chat) = await Answering();
        chat.Draft = "ต่อคิว";
        chat.Send(queued: true);
        await Until(() => socket.SentTypes().Contains("chat-send"));
        await Task.Delay(200);
        ui.Pump();
        Assert.Empty(Cancels(socket));
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task Stop_names_the_running_turn_and_an_old_core_gets_the_old_abort_for_that_turn()
    {
        var (session, socket, chat) = await Answering();
        chat.Stop();
        Assert.True(chat.Stopping);
        await Until(() => Cancels(socket).Length == 1);
        Assert.Contains("w-old", Cancels(socket)[0]);
        Assert.DoesNotContain("abort", socket.SentTypes());

        // A core from before WP2: the same turn still runs, so the old abort stops it.
        socket.Push(OldCore);
        await Until(() => socket.SentTypes().Contains("abort"));
        Assert.True(chat.Stopping);
        Assert.DoesNotContain(chat.Items.OfType<NoteItem>(), note => note.Bad);

        // Known now: the next stop is an abort straight away, no round trip wasted on cancel-send.
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        await Until(() => !chat.Stopping);
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Busy);
        var aborts = socket.SentTypes().Count(type => type == "abort");
        chat.Stop();
        await Until(() => socket.SentTypes().Count(type => type == "abort") == aborts + 1);
        Assert.Single(Cancels(socket));
        session.End();
    }

    [Fact]
    public async Task An_old_core_refusal_that_comes_after_the_turn_ended_aborts_nothing()
    {
        var (session, socket, chat) = await Answering();
        chat.Stop();
        await Until(() => Cancels(socket).Length == 1);
        // On a slow link the turn ended (and the next began) before the refusal came back.
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"จบ"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        socket.Push("""{"type":"busy","chatId":1}""");
        socket.Push(OldCore);
        await Until(() => !chat.Stopping);
        await Task.Delay(150);
        ui.Pump();
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task Aborted_by_cancel_send_keeps_stopping_until_the_turn_really_finishes()
    {
        var (session, socket, chat) = await Answering();
        chat.Stop();
        await Until(() => Cancels(socket).Length == 1);
        socket.Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-old","state":"aborted"}""");
        await Task.Delay(100);
        ui.Pump();
        Assert.True(chat.Stopping);
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"aborted","text":""}}""");
        await Until(() => !chat.Stopping);
        session.End();
    }

    [Fact]
    public async Task A_turn_with_no_client_message_is_stopped_with_abort()
    {
        var (session, socket, chat) = await Answering(queue: false);
        chat.Stop();
        await Until(() => socket.SentTypes().Contains("abort"));
        Assert.Empty(Cancels(socket));
        session.End();
    }

    [Fact]
    public async Task Esc_Esc_takes_the_message_back_then_stops_even_with_its_words_back_in_the_box()
    {
        var (session, socket, chat) = await Answering(queue: false);
        chat.Draft = "รอก่อน";
        chat.Send(queued: true);
        Assert.True(chat.EscapeStops(""));
        chat.Escape();
        Assert.Empty(chat.Timeline.PendingList);
        Assert.Equal("รอก่อน", chat.Draft);
        Assert.DoesNotContain("abort", socket.SentTypes());

        // The words that came back do not block the second Esc (the box shows \r line ends too).
        Assert.True(chat.EscapeStops("รอก่อน"));
        chat.Escape();
        await Until(() => socket.SentTypes().Contains("abort"));
        // Typing something new makes Esc an ordinary key again.
        Assert.False(chat.EscapeStops("รอก่อน และอีกนิด"));
        session.End();
    }

    [Fact]
    public async Task Esc_does_nothing_when_nothing_runs_or_waits()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        Assert.False(chat.EscapeStops(""));
        session.End();
    }

    [Fact]
    public async Task Back_to_the_box_of_a_send_that_left_tells_the_core_but_a_refused_one_does_not()
    {
        var (session, socket) = await Online();
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        chat.Draft = "ไปแล้ว";
        chat.Send();
        var left = chat.Timeline.PendingList.Single().ClientId;
        await Wait.Until(() => session.Outbox.TryGet(left, out var entry) && entry.FirstSent is not null);
        chat.DiscardPending(left);
        await Until(() => Cancels(socket).Any(text => text.Contains(left)));
        Assert.Equal("ไปแล้ว", chat.Draft);

        chat.Draft = "";
        chat.Draft = "ถูกปฏิเสธ";
        chat.Send();
        var refused = chat.Timeline.PendingList.Single().ClientId;
        socket.Push($$"""{"type":"error","message":"Chat #1 does not exist.","code":"E-CONFIG","clientId":"{{refused}}"}""");
        await Until(() => chat.Items.OfType<PendingItem>().Single().HasFailed);
        chat.DiscardPending(refused);
        await Task.Delay(100);
        Assert.DoesNotContain(Cancels(socket), text => text.Contains(refused));
        session.End();
    }

    private static string UserEcho(long id, string? clientId)
    {
        var client = clientId is null ? "" : $",\"clientId\":\"{clientId}\"";
        return "{\"type\":\"chat-message\",\"chatId\":1,\"sessionId\":1,\"message\":{\"id\":" + id
            + ",\"role\":\"user\",\"agent\":\"\",\"text\":\"ถาม\",\"createdAt\":\"x\",\"attachments\":[],\"tools\":[],\"replyTo\":null,\"forwardedFrom\":null" + client + "}}";
    }

    [Fact]
    public async Task With_the_queue_snapshot_still_parked_the_stop_names_the_turns_own_message()
    {
        // On a slow link the core parks the queue snapshot behind the stream: only the echo is here.
        var (session, socket, chat) = await Answering(queue: false);
        socket.Push(UserEcho(7, "w-mine"));
        await Until(() => chat.Timeline.MessageList.Count == 1);
        chat.Stop();
        await Until(() => Cancels(socket).Length == 1);
        Assert.Contains("w-mine", Cancels(socket)[0]);
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task A_stop_the_core_does_not_match_falls_back_to_abort_for_the_same_turn_only()
    {
        var (session, socket, chat) = await Answering(queue: false);
        socket.Push(UserEcho(7, "w-earlier"));
        await Until(() => chat.Timeline.MessageList.Count == 1);
        chat.Stop();
        await Until(() => Cancels(socket).Length == 1);
        // That message is not what runs (a turn with no client message): the core says unknown.
        socket.Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-earlier","state":"unknown"}""");
        await Until(() => socket.SentTypes().Contains("abort"));
        Assert.True(chat.Stopping);
        session.End();
    }

    [Fact]
    public async Task An_unknown_after_the_turn_ended_aborts_nothing()
    {
        var (session, socket, chat) = await Answering(queue: false);
        socket.Push(UserEcho(7, "w-mine"));
        await Until(() => chat.Timeline.MessageList.Count == 1);
        chat.Stop();
        await Until(() => Cancels(socket).Length == 1);
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"จบ"}}""");
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        socket.Push("""{"type":"chat-cancelled","chatId":1,"clientId":"w-mine","state":"unknown"}""");
        await Until(() => !chat.Stopping);
        await Task.Delay(150);
        ui.Pump();
        Assert.DoesNotContain("abort", socket.SentTypes());
        session.End();
    }

    [Fact]
    public async Task The_message_of_a_turn_that_already_ended_is_never_named_by_a_stop()
    {
        var (session, socket, chat) = await Answering(queue: false);
        socket.Push(UserEcho(7, "w-before"));
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-finish","reason":"stop","text":"จบ"}}""");
        // The next turn runs, and its own message has not come yet (the slow link): abort straight away.
        socket.Push("""{"type":"chat-event","chatId":1,"sessionId":1,"agent":"mimi","event":{"type":"run-start","agent":"mimi","model":"m"}}""");
        socket.Push("""{"type":"busy","chatId":1}""");
        await Until(() => chat.Timeline.MessageList.Count == 1 && chat.Busy);
        chat.Stop();
        await Until(() => socket.SentTypes().Contains("abort"));
        Assert.Empty(Cancels(socket));
        session.End();
    }

    [Fact]
    public async Task A_turn_whose_message_came_from_elsewhere_is_stopped_with_abort()
    {
        var (session, socket, chat) = await Answering(queue: false);
        socket.Push(UserEcho(7, null)); // Telegram, a schedule: no clientId
        await Until(() => chat.Timeline.MessageList.Count == 1);
        chat.Stop();
        await Until(() => socket.SentTypes().Contains("abort"));
        Assert.Empty(Cancels(socket));
        session.End();
    }

    [Fact]
    public async Task The_stop_line_leads_the_status_while_a_stop_is_on_its_way()
    {
        var (session, socket, chat) = await Answering();
        chat.Stop();
        Assert.StartsWith("กำลังหยุด…", chat.Status);
        session.End();
    }

    [Fact]
    public async Task Slash_at_the_start_offers_only_the_skills_the_chats_agents_have()
    {
        var (session, socket) = await Online();
        socket.Push("""{"type":"agents","agents":[{"name":"mimi","displayName":"มิมิ","skills":["summarize","translate"]},{"name":"milo","skills":["search"]}],"defaultAgent":"mimi"}""");
        await Until(() => session.Agents.TryGetValue("mimi", out var agent) && agent.Skills is { Count: 2 });
        var chat = new ChatViewModel(session);
        chat.Open(1);
        socket.Push("""{"type":"chat-history","chat":{"id":1,"kind":"direct","agents":["mimi"]},"session":{"id":1,"chatId":1},"sessions":[],"messages":[],"hasMore":false}""");
        await Until(() => chat.Timeline.Loaded);
        Assert.True(chat.HasSkillCommands);

        Assert.Equal(["summarize"], chat.SlashOptions("/su", 3));
        Assert.Equal(["translate"], chat.SlashOptions("/tr", 3));
        Assert.Equal(["summarize", "translate"], chat.SlashOptions("/", 1));
        Assert.Empty(chat.SlashOptions("/sea", 4)); // สกิลของ agent ที่ไม่ได้อยู่ในแชตนี้
        Assert.Empty(chat.SlashOptions("hello /su", 9)); // ต้องอยู่ต้นข้อความ
        Assert.Empty(chat.SlashOptions("/su mehr", 8)); // พิมพ์อาร์กิวเมนต์แล้ว = ไม่ใช่รายการอีก
        var (text, caret) = Mentions.SlashApply("", 0, "summarize");
        Assert.Equal("/summarize ", text);
        Assert.Equal(11, caret);
        var (filled, at) = Mentions.SlashApply("/su now", 3, "summarize");
        Assert.Equal("/summarize  now", filled);
        Assert.Equal(11, at);
        session.End();
    }
}

public class ConnectViewModelTests
{
    [Fact]
    public async Task A_single_core_asks_for_its_token_and_checks_it()
    {
        using var server = new LocalServer
        {
            Handle = async context =>
            {
                var path = context.Request.Url!.AbsolutePath;
                if (path == "/health")
                {
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"ok":true,"version":"0.8.1","api":1,"minClientApi":1}"""));
                    return;
                }
                var ok = context.Request.Headers["Authorization"] == "Bearer right-token";
                context.Response.StatusCode = ok ? 200 : 401;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(ok ? """{"chats":[]}""" : """{"error":"Missing or wrong token."}"""));
            },
        };
        using var http = new HttpClient();
        var connect = new ConnectViewModel(new MimiApi(http, () => null, () => null)) { ServerText = server.Url };
        SignedIn? done = null;
        connect.Done += value => done = value;
        await connect.Check();
        Assert.Equal(ConnectStep.Token, connect.Step);
        connect.Token = "wrong";
        await connect.SignIn();
        Assert.Null(done);
        Assert.Contains("ไม่ถูกต้อง", connect.Error);
        connect.Token = "right-token";
        connect.NotMyDevice = true;
        await connect.SignIn();
        Assert.NotNull(done);
        Assert.Equal("right-token", done!.Token);
        Assert.False(done.Gateway);
        Assert.False(done.Remember);
        Assert.Equal("", connect.Token); // not kept in the screen
    }

    [Fact]
    public async Task The_gateway_asks_for_the_code_when_the_account_has_two_factor()
    {
        using var server = new LocalServer
        {
            Handle = async context =>
            {
                var path = context.Request.Url!.AbsolutePath;
                if (path == "/health")
                {
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"ok":true,"version":"0.8.1","api":1,"minClientApi":1,"accounts":true}"""));
                    return;
                }
                Assert.Equal("application/json; charset=utf-8", context.Request.ContentType);
                var body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
                if (!body.Contains("\"code\""))
                {
                    context.Response.StatusCode = 401;
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"error":"Enter the code from your authenticator app.","twoFactor":true}"""));
                    return;
                }
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"token":"session-token","username":"tester","expiresAt":"x","webhookBase":"/h/x"}"""));
            },
        };
        using var http = new HttpClient();
        var connect = new ConnectViewModel(new MimiApi(http, () => null, () => null)) { ServerText = server.Url };
        SignedIn? done = null;
        connect.Done += value => done = value;
        await connect.Check();
        Assert.Equal(ConnectStep.Credentials, connect.Step);
        connect.Username = "Tester";
        connect.Password = "a long password";
        await connect.SignIn();
        Assert.True(connect.NeedsCode);
        Assert.Null(done);
        connect.Code = "123456";
        await connect.SignIn();
        Assert.Equal("session-token", done?.Token);
        Assert.True(done!.Gateway);
        Assert.Equal("", connect.Password); // the password is not kept
    }

    [Fact]
    public async Task A_core_that_needs_a_newer_app_says_so()
    {
        using var server = new LocalServer
        {
            Handle = async context => await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"ok":true,"version":"9.0.0","api":5,"minClientApi":4}""")),
        };
        using var http = new HttpClient();
        var connect = new ConnectViewModel(new MimiApi(http, () => null, () => null)) { ServerText = server.Url };
        await connect.Check();
        Assert.Equal(ConnectStep.Server, connect.Step);
        Assert.Contains("อัปเดต", connect.Error);
    }
}
