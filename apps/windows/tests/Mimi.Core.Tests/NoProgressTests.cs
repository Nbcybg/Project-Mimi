using System.Net;
using Mimi.Core.Net;

namespace Mimi.Core.Tests;

/// <summary>The HTTP timeout of WP1b counts progress: a stalled request ends, a slow one that keeps moving does not.</summary>
public class NoProgressTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => send(request, cancel);
    }

    private sealed class Streaming(int chunks, TimeSpan gap) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var i = 0; i < chunks; i++)
            {
                await Task.Delay(gap);
                await stream.WriteAsync(new byte[] { 1 });
                await stream.FlushAsync();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = chunks;
            return true;
        }
    }

    [Fact]
    public async Task A_request_that_says_nothing_is_given_up()
    {
        using var http = new HttpClient(new NoProgressHandler(new Handler(async (_, cancel) =>
        {
            await Task.Delay(2000, cancel);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("late") };
        }), TimeSpan.FromMilliseconds(100)));
        // B4: like HttpClient.Timeout, a stall surfaces as a TaskCanceledException carrying the
        // TimeoutException inside — callers that catch TaskCanceledException keep working.
        var stall = await Assert.ThrowsAsync<TaskCanceledException>(() => http.GetAsync("http://localhost/x"));
        Assert.IsType<TimeoutException>(stall.InnerException);
    }

    [Fact]
    public async Task A_stall_is_caught_by_a_task_canceled_handler()
    {
        using var http = new HttpClient(new NoProgressHandler(new Handler(async (_, cancel) =>
        {
            await Task.Delay(2000, cancel);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("late") };
        }), TimeSpan.FromMilliseconds(100)));
        var caught = false;
        try
        {
            await http.GetAsync("http://localhost/x");
        }
        catch (TaskCanceledException error)
        {
            caught = error.InnerException is TimeoutException;
        }
        Assert.True(caught);
    }

    /// <summary>A body that sends a little and then hangs, ignoring cancellation, as a dead link mid-download does.</summary>
    private sealed class Stalling : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(new byte[] { 1, 2 });
            await stream.FlushAsync();
            await Task.Delay(Timeout.Infinite);
        }

        // Like a network answer: the stream at once, its bytes later (here: two, then nothing).
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StallingStream());

        protected override bool TryComputeLength(out long length)
        {
            length = 100;
            return true;
        }
    }

    private sealed class StallingStream : Stream
    {
        private int handed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => handed; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (handed++ == 0)
            {
                buffer.Span[0] = 1;
                return 1;
            }
            await Task.Delay(Timeout.Infinite); // ignores the token on purpose
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task An_answer_that_stops_in_the_middle_of_its_body_is_given_up()
    {
        using var http = new HttpClient(new NoProgressHandler(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new Stalling(),
        })), TimeSpan.FromMilliseconds(200))) { Timeout = Timeout.InfiniteTimeSpan };
        var started = DateTime.UtcNow;
        var stall = await Assert.ThrowsAsync<TaskCanceledException>(() => http.GetByteArrayAsync("http://localhost/x"));
        Assert.IsType<TimeoutException>(stall.InnerException);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        // The same with the headers-first read the uploads and pictures use.
        using var response = await http.GetAsync("http://localhost/x", HttpCompletionOption.ResponseHeadersRead);
        var midBody = await Assert.ThrowsAsync<TaskCanceledException>(async () =>
        {
            using var stream = await response.Content.ReadAsStreamAsync();
            await stream.CopyToAsync(Stream.Null);
        });
        Assert.IsType<TimeoutException>(midBody.InnerException);
    }

    [Fact]
    public async Task A_slow_answer_that_keeps_sending_bytes_is_not_given_up()
    {
        using var http = new HttpClient(new NoProgressHandler(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new Streaming(chunks: 8, gap: TimeSpan.FromMilliseconds(50)),
        })), TimeSpan.FromMilliseconds(150)));
        var body = await http.GetStringAsync("http://localhost/x");
        Assert.Equal("\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001", body);
    }
}
