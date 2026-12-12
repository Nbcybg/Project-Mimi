using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>
/// WP3 of the slow-network plan: a chat-send is retried under its own clientId, 1 s → 60 s, never
/// given up while the core still sends bytes, and after the tries it waits for "send again" or "cancel".
/// </summary>
public class OutboxTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Send = """{"type":"chat-send","chatId":1,"text":"hi","clientId":"c-1"}""";

    [Fact]
    public void The_backoff_doubles_from_one_second_to_a_minute()
    {
        var outbox = new Outbox { MaxTries = 8 };
        Assert.True(outbox.Track("c-1", Send, T0));
        // The next try is at +1, +2, +4 … and stops at +60.
        int[] expected = [1, 2, 4, 8, 16, 32, 60, 60, 60];
        var now = T0;
        foreach (var seconds in expected)
        {
            Assert.Single(outbox.Due(now));
            outbox.MarkSent("c-1", now);
            Assert.True(outbox.TryGet("c-1", out var entry));
            Assert.Equal(TimeSpan.FromSeconds(seconds), entry.NextTry - now);
            now = entry.NextTry;
        }
    }

    [Fact]
    public void Bytes_from_the_core_mean_slow_not_dead_and_do_not_use_a_try()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1), ProgressGrace = TimeSpan.FromSeconds(5) };
        outbox.Track("c-1", Send, T0);
        outbox.MarkSent("c-1", T0);
        Assert.True(outbox.TryGet("c-1", out var first));
        Assert.Equal(1, first.Tries);

        // A byte came after the send: the deadline moves, the try count stays.
        outbox.Tick(T0.AddSeconds(1), lastInbound: T0.AddMilliseconds(500));
        Assert.True(outbox.TryGet("c-1", out var kept));
        Assert.Equal(1, kept.Tries);
        Assert.Empty(outbox.Due(T0.AddSeconds(1)));

        // Nothing more comes: it is due again after the grace.
        outbox.Tick(T0.AddSeconds(7), lastInbound: T0.AddMilliseconds(500));
        Assert.Single(outbox.Due(T0.AddSeconds(7)));
    }

    [Fact]
    public void After_the_tries_it_waits_as_failed_until_the_person_chooses()
    {
        var outbox = new Outbox { MaxTries = 5, FirstBackoff = TimeSpan.FromMilliseconds(1) };
        outbox.Track("c-1", Send, T0);
        var now = T0;
        for (var i = 0; i < 6; i++)
        {
            outbox.MarkSent("c-1", now);
            now = outbox.TryGet("c-1", out var entry) ? entry.NextTry : now;
        }
        outbox.Tick(now, lastInbound: T0);
        Assert.True(outbox.TryGet("c-1", out var failed));
        Assert.Equal(OutboxState.Failed, failed.State);

        // Send again: the same words under the same id, from the first try.
        Assert.True(outbox.Retry("c-1", now));
        Assert.True(outbox.TryGet("c-1", out var again));
        Assert.Equal(OutboxState.Queued, again.State);
        Assert.Equal(0, again.Tries);
        Assert.Single(outbox.Due(now));

        // Cancel: nothing more goes out.
        outbox.MarkSent("c-1", now);
        Assert.True(outbox.Cancel("c-1"));
        Assert.Empty(outbox.Due(now.AddMinutes(5)));
        Assert.False(outbox.TryGet("c-1", out _));
    }

    [Fact]
    public void An_ack_ends_it_and_a_refusal_fails_it()
    {
        var outbox = new Outbox();
        outbox.Track("c-1", Send, T0);
        outbox.MarkSent("c-1", T0);
        var changes = new List<OutboxEntry>();
        outbox.Changed += entry => changes.Add(entry);
        Assert.True(outbox.Ack("c-1"));
        Assert.Equal(OutboxState.Acked, changes[^1].State);
        Assert.False(outbox.TryGet("c-1", out _));

        outbox.Track("c-2", Send, T0);
        outbox.MarkSent("c-2", T0);
        Assert.True(outbox.Fail("c-2", "no chat"));
        Assert.Equal(OutboxState.Failed, changes[^1].State);
        Assert.Equal("no chat", changes[^1].Error);
    }

    [Fact]
    public void The_cancel_and_stop_frames_are_under_100_bytes()
    {
        var cancel = CancelFrames.CancelSend(1, "w-1a2b3c4d-5");
        Assert.Equal("""{"type":"cancel-send","chatId":1,"clientId":"w-1a2b3c4d-5"}""", cancel);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(cancel) < 100);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(ClientFrames.Abort(1)) < 100);
    }

    [Fact]
    public void Cancel_says_whether_the_frame_had_left_or_only_ever_lived_here()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1) };
        Assert.True(outbox.Track("c-1", Send, T0));
        Assert.True(outbox.TryGet("c-1", out var queued));
        Assert.True(queued.StillHere);
        // Never sent: dropping it is purely local (no cancel-send is needed).
        Assert.True(outbox.Cancel("c-1", out var sent));
        Assert.False(sent);

        Assert.True(outbox.Track("c-2", Send, T0));
        outbox.MarkSent("c-2", T0);
        Assert.True(outbox.TryGet("c-2", out var left));
        Assert.False(left.StillHere);
        // It went out: the core must be told to drop or abort it.
        Assert.True(outbox.Cancel("c-2", out sent));
        Assert.True(sent);
        // Already gone: nothing to cancel, and nothing to send for it.
        Assert.False(outbox.Cancel("c-2", out _));
        Assert.False(outbox.Cancel("never", out _));
    }

    [Fact]
    public void A_send_queued_again_after_a_drop_still_counts_as_one_that_left()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1) };
        outbox.Track("c-1", Send, T0);
        outbox.MarkSent("c-1", T0);
        outbox.Resume(T0.AddSeconds(2)); // a new socket: back to Queued for the resend
        Assert.True(outbox.TryGet("c-1", out var again));
        Assert.Equal(OutboxState.Queued, again.State);
        // The first copy may be on the core already: the cancel must reach it.
        Assert.True(outbox.Cancel("c-1", out var sent));
        Assert.True(sent);
    }

    [Fact]
    public void A_send_that_failed_while_offline_without_ever_leaving_is_cancelled_locally()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1), MaxBackoff = TimeSpan.FromSeconds(1), MaxTries = 5 };
        outbox.Track("c-1", Send, T0);
        // No socket at all: the turns count, but nothing is ever written.
        for (var second = 0; second < 30; second++) outbox.Tick(T0.AddSeconds(second), T0.AddSeconds(-60), canSend: false);
        Assert.True(outbox.TryGet("c-1", out var failed));
        Assert.Equal(OutboxState.Failed, failed.State);
        Assert.True(failed.StillHere);
        Assert.True(outbox.Cancel("c-1", out var sent));
        Assert.False(sent);
    }

    [Fact]
    public void A_send_that_failed_after_leaving_needs_the_core_told()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1) };
        outbox.Track("c-1", Send, T0);
        outbox.MarkSent("c-1", T0);
        outbox.Fail("c-1", "no answer");
        Assert.True(outbox.Cancel("c-1", out var sent));
        Assert.True(sent);
    }

    [Fact]
    public void A_cancelled_send_never_goes_out_again_and_says_so_once()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromMilliseconds(100) };
        var seen = new List<OutboxEntry>();
        outbox.Changed += seen.Add;
        outbox.Track("c-1", Send, T0);
        outbox.MarkSent("c-1", T0);
        Assert.True(outbox.Cancel("c-1"));
        var cancelled = Assert.Single(seen, entry => entry.State == OutboxState.Cancelled);
        Assert.NotNull(cancelled.FirstSent);

        var later = T0.AddMinutes(5);
        outbox.Tick(later, later);
        outbox.Resume(later);
        Assert.Empty(outbox.Due(later));
        Assert.Null(outbox.MarkSent("c-1", later));
        Assert.False(outbox.Retry("c-1", later));
        Assert.False(outbox.Ack("c-1"));
        Assert.False(outbox.Fail("c-1", "late"));
        Assert.Single(seen, entry => entry.State == OutboxState.Cancelled);
        Assert.Empty(outbox.Entries);
    }

    [Fact]
    public void Clearing_cancels_every_waiting_send()
    {
        var outbox = new Outbox();
        var seen = new List<OutboxEntry>();
        outbox.Changed += seen.Add;
        outbox.Track("c-1", Send, T0);
        outbox.Track("c-2", Send, T0);
        outbox.MarkSent("c-2", T0);
        outbox.Clear();
        Assert.Empty(outbox.Entries);
        Assert.Equal(2, seen.Count(entry => entry.State == OutboxState.Cancelled));
        Assert.Empty(outbox.Due(T0.AddMinutes(1)));
    }

    [Fact]
    public void With_no_socket_the_turns_still_count_and_end_in_failed()
    {
        var outbox = new Outbox { MaxTries = 5, FirstBackoff = TimeSpan.FromSeconds(1) };
        outbox.Track("c-1", Send, T0);
        var now = T0;
        // Every due turn the link cannot take is a try: 1, 2, 4, 8, 16, 32 s … then failed.
        for (var i = 0; i < 20; i++)
        {
            outbox.Tick(now, lastInbound: T0, canSend: false);
            Assert.True(outbox.TryGet("c-1", out var entry));
            if (entry.State == OutboxState.Failed) break;
            Assert.Equal(OutboxState.Queued, entry.State);
            now = entry.NextTry;
        }
        Assert.True(outbox.TryGet("c-1", out var failed));
        Assert.Equal(OutboxState.Failed, failed.State);
        Assert.Equal(6, failed.Tries);
        Assert.Equal(TimeSpan.FromSeconds(1 + 2 + 4 + 8 + 16 + 32), now - T0);
    }

    [Fact]
    public void Bytes_arriving_while_not_online_are_a_slow_link_not_a_lost_one()
    {
        var outbox = new Outbox { MaxTries = 5, FirstBackoff = TimeSpan.FromSeconds(1), ProgressGrace = TimeSpan.FromSeconds(5) };
        outbox.Track("c-1", Send, T0);
        // A big welcome keeps loading for minutes: not one try is used up.
        for (var second = 1; second < 300; second++)
        {
            var now = T0.AddSeconds(second);
            outbox.Tick(now, lastInbound: now, canSend: false);
        }
        Assert.True(outbox.TryGet("c-1", out var entry));
        Assert.Equal(0, entry.Tries);
        Assert.True(entry.Waiting);
    }

    [Fact]
    public void A_new_socket_sends_what_waited_at_once_not_after_the_backoff()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1) };
        outbox.Track("c-1", Send, T0);
        var now = T0;
        for (var i = 0; i < 7; i++)
        {
            outbox.MarkSent("c-1", now);
            now = outbox.TryGet("c-1", out var entry) ? entry.NextTry : now;
        }
        Assert.True(outbox.TryGet("c-1", out var waiting));
        Assert.Equal(TimeSpan.FromSeconds(60), waiting.NextTry - waiting.LastSent);
        var back = waiting.LastSent.AddSeconds(2);
        Assert.Empty(outbox.Due(back));
        outbox.Resume(back);
        Assert.Single(outbox.Due(back));
        Assert.NotNull(outbox.MarkSent("c-1", back));
    }

    [Fact]
    public void A_send_waits_at_least_the_ack_floor_before_going_out_again()
    {
        var outbox = new Outbox { FirstBackoff = TimeSpan.FromSeconds(1), AckFloor = TimeSpan.FromSeconds(3) };
        var big = Send.Replace("\"hi\"", $"\"{new string('x', 3 * 1024)}\"");
        outbox.Track("c-1", big, T0);
        var sent = outbox.MarkSent("c-1", T0)!;
        // 3 s of round trips + about 1 s for 3 KB to leave at 3 KB/s, not the 1 s first backoff.
        Assert.InRange((sent.NextTry - T0).TotalSeconds, 4.0, 4.1);
        // Once the backoff is longer than the floor, the backoff rules.
        var now = sent.NextTry;
        for (var i = 0; i < 5; i++)
        {
            outbox.MarkSent("c-1", now);
            now = outbox.TryGet("c-1", out var entry) ? entry.NextTry : now;
        }
        Assert.True(outbox.TryGet("c-1", out var later));
        Assert.Equal(TimeSpan.FromSeconds(32), later.NextTry - later.LastSent);
    }

    [Theory]
    [InlineData("""{"type":"chat-send","chatId":1,"clientId":"a"}""", true, "a")]
    [InlineData("""{"type":"chat-send","chatId":1}""", false, "")]
    [InlineData("""{"type":"abort","chatId":1}""", false, "")]
    [InlineData("""{"type":"chat-send","chatId":1,"clientId":"x"}tail""", false, "")]
    public void Only_a_real_chat_send_with_a_client_id_is_tracked(string frame, bool send, string id)
    {
        Assert.Equal(send, Outbox.IsChatSend(frame, out var clientId));
        Assert.Equal(id, clientId);
    }

    // ---------- with the socket ----------

    private const string Welcome = """{"type":"welcome","agents":[],"defaultAgent":"","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    private static async Task<(MimiSocket Socket, FakeSocket Fake)> Online()
    {
        var fake = new FakeSocket();
        var socket = new MimiSocket(() => fake, () => ("http://localhost:8787", "t"), "1.0", tickEvery: TimeSpan.FromMilliseconds(20));
        socket.Outbox.FirstBackoff = TimeSpan.FromMilliseconds(100);
        socket.Start();
        await Wait.Until(() => socket.State is SocketState.Connecting);
        fake.Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        return (socket, fake);
    }

    private static int Sends(FakeSocket fake, string clientId)
    {
        lock (fake.Sent) return fake.Sent.Count(text => text.Contains("\"chat-send\"") && text.Contains(clientId));
    }

    [Fact]
    public async Task A_send_is_tried_again_under_the_same_id_until_the_ack()
    {
        var (socket, fake) = await Online();
        using var held = socket;
        socket.Send(ClientFrames.ChatSend(1, "hello", [], "c-1"));
        await Wait.Until(() => Sends(fake, "c-1") >= 2, 3000);
        // Every try is the same message, never a new one.
        lock (fake.Sent) Assert.All(fake.Sent.Where(text => text.Contains("c-1")), text => Assert.Contains("\"clientId\":\"c-1\"", text));

        fake.Push("""{"type":"chat-ack","chatId":1,"clientId":"c-1"}""");
        await Wait.Until(() => !socket.Outbox.TryGet("c-1", out _));
        var after = Sends(fake, "c-1");
        await Task.Delay(300);
        Assert.Equal(after, Sends(fake, "c-1"));
    }

    [Fact]
    public async Task Bytes_from_the_core_hold_the_retry_back()
    {
        var (socket, fake) = await Online();
        using var held = socket;
        socket.Outbox.FirstBackoff = TimeSpan.FromMilliseconds(500);
        socket.Outbox.ProgressGrace = TimeSpan.FromMilliseconds(150);
        socket.Send(ClientFrames.ChatSend(1, "hello", [], "c-1"));
        Assert.True(socket.Outbox.TryGet("c-1", out var first));
        Assert.Equal(1, first.Tries);
        // The core keeps talking (a big frame, a stream): the send must not be called dead.
        for (var i = 0; i < 10; i++)
        {
            fake.PushBytes(1024);
            await Task.Delay(30);
        }
        Assert.True(socket.Outbox.TryGet("c-1", out var during));
        Assert.Equal(first.Tries, during.Tries);
        // It goes quiet: the backoff goes on.
        await Wait.Until(() => Sends(fake, "c-1") >= 2, 3000);
    }

    [Fact]
    public async Task A_link_that_never_comes_back_ends_in_failed_for_the_buttons()
    {
        // The core is unreachable: the connection never opens, no byte ever comes.
        var socket = new MimiSocket(() => new NeverConnects(), () => ("http://localhost:8787", "t"), "1.0", tickEvery: TimeSpan.FromMilliseconds(20));
        using var held = socket;
        socket.Outbox.MaxTries = 5;
        socket.Outbox.FirstBackoff = TimeSpan.FromMilliseconds(10);
        socket.Outbox.MaxBackoff = TimeSpan.FromMilliseconds(40);
        socket.Start();
        socket.Send(ClientFrames.ChatSend(1, "hello", [], "c-1"));
        await Wait.Until(() => socket.Outbox.TryGet("c-1", out var entry) && entry.State == OutboxState.Failed, 5000);
    }

    [Fact]
    public async Task After_a_drop_the_waiting_send_goes_out_on_the_new_socket_at_once()
    {
        var first = new FakeSocket();
        var second = new FakeSocket();
        var made = 0;
        var socket = new MimiSocket(() => Interlocked.Increment(ref made) == 1 ? first : second, () => ("http://localhost:8787", "t"), "1.0", tickEvery: TimeSpan.FromMilliseconds(20));
        using var held = socket;
        socket.Start();
        await Wait.Until(() => socket.State is SocketState.Connecting);
        first.Push(Welcome);
        await Wait.Until(() => socket.IsOnline);
        // A long backoff: without the resume the second socket would wait a minute.
        socket.Outbox.FirstBackoff = TimeSpan.FromSeconds(60);
        socket.Send(ClientFrames.ChatSend(1, "hello", [], "c-1"));
        await Wait.Until(() => Sends(first, "c-1") == 1);
        first.Close(1006);
        await Wait.Until(() => made == 2, 5000);
        second.Push(Welcome);
        await Wait.Until(() => Sends(second, "c-1") == 1, 3000);
        // Still the same message: the core dedups by its id.
        lock (second.Sent) Assert.Contains(second.Sent, text => text.Contains("\"clientId\":\"c-1\""));
    }

    /// <summary>A core that cannot be reached: the handshake never ends.</summary>
    private sealed class NeverConnects : IWebSocketConnection
    {
        public event Action<int>? BytesReceived
        {
            add { }
            remove { }
        }

        public async Task ConnectAsync(Uri url, CancellationToken cancel) => await Task.Delay(Timeout.Infinite, cancel);
        public Task SendAsync(string text, CancellationToken cancel) => Task.CompletedTask;

        public async Task<(string? Text, int? CloseCode)> ReceiveAsync(CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            return (null, null);
        }

        public void Abort()
        {
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task An_error_for_the_send_marks_it_failed_instead_of_retrying()
    {
        var (socket, fake) = await Online();
        using var held = socket;
        socket.Send(ClientFrames.ChatSend(1, "hello", [], "c-1"));
        await Wait.Until(() => Sends(fake, "c-1") == 1);
        fake.Push("""{"type":"error","message":"Chat #1 does not exist.","code":"E-CONFIG","clientId":"c-1"}""");
        await Wait.Until(() => socket.Outbox.TryGet("c-1", out var entry) && entry.State == OutboxState.Failed);
        await Task.Delay(300);
        Assert.Equal(1, Sends(fake, "c-1"));
    }
}
