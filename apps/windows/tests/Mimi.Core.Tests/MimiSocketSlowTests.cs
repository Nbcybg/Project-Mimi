using Mimi.Core.Net;

namespace Mimi.Core.Tests;

/// <summary>
/// Cause B of the slow-network plan (docs/plan-2026-12-09-slow-network-cancel-resources.md §1):
/// the Windows socket judges "no traffic" by complete frames, so a big frame that keeps arriving
/// in pieces over a working link is called dead. Off by default; MIMI_SLOW_TEST=1 turns it on.
/// It fails on today's MimiSocket - that is the proof - and passes once liveness counts bytes.
/// </summary>
public class MimiSocketSlowTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("MIMI_SLOW_TEST") == "1";

    [Fact]
    public async Task A_socket_that_keeps_receiving_bytes_is_not_dropped()
    {
        if (!Enabled) return;
        // 18 chunks every 500 ms = 9 s of a single frame: longer than ping (200 ms) + 5 s.
        var connection = new ChunkedConnection(chunks: 18, chunkDelay: TimeSpan.FromMilliseconds(500), chunkBytes: 8 * 1024);
        var made = 0;
        using var socket = new MimiSocket(
            () => Interlocked.Increment(ref made) == 1 ? connection : new SilentConnection(),
            () => ("http://127.0.0.1:8787", "slow-token"),
            "test",
            pingEvery: TimeSpan.FromMilliseconds(200),
            quietAfter: TimeSpan.FromSeconds(60),
            probeFor: TimeSpan.FromSeconds(60),
            deadAfter: TimeSpan.FromSeconds(2),
            tickEvery: TimeSpan.FromMilliseconds(100));
        socket.Start();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (connection.Aborts == 0 && !connection.MessageDelivered && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(
            connection.Aborts == 0,
            $"the socket was called dead after {connection.AbortedAtBytes} bytes while the frame was still arriving (cause B)");
        Assert.True(connection.MessageDelivered);
    }

    /// <summary>A core frame that arrives in small pieces over seconds, as a slow link does.</summary>
    private sealed class ChunkedConnection(int chunks, TimeSpan chunkDelay, int chunkBytes) : IWebSocketConnection
    {
        private int calls;
        private int aborts;
        private int abortedAtBytes;
        private int received;
        private volatile bool delivered;

        public event Action<int>? BytesReceived;

        public int Aborts => Volatile.Read(ref aborts);
        public int AbortedAtBytes => Volatile.Read(ref abortedAtBytes);
        public int ReceivedBytes => Volatile.Read(ref received);
        public bool MessageDelivered => delivered;

        public Task ConnectAsync(Uri url, CancellationToken cancel) => Task.CompletedTask;

        public Task SendAsync(string text, CancellationToken cancel) => Task.CompletedTask;

        public async Task<(string? Text, int? CloseCode)> ReceiveAsync(CancellationToken cancel)
        {
            if (Interlocked.Increment(ref calls) > 1) await Task.Delay(Timeout.Infinite, cancel);
            for (var index = 0; index < chunks; index += 1)
            {
                await Task.Delay(chunkDelay, cancel);
                Interlocked.Add(ref received, chunkBytes);
                BytesReceived?.Invoke(chunkBytes);
            }
            delivered = true;
            return (new string('x', chunks * chunkBytes), null);
        }

        // The real socket closes here; the fake keeps the bytes coming so the test can tell
        // "the client was dropped" apart from "the frame finished".
        public void Abort()
        {
            Volatile.Write(ref abortedAtBytes, Volatile.Read(ref received));
            Interlocked.Increment(ref aborts);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The connection after the retry: it never gets anywhere, so the retry loop parks.</summary>
    private sealed class SilentConnection : IWebSocketConnection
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
}
