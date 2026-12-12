using System.Net;

namespace Mimi.Core.Net;

/// <summary>
/// An HTTP timeout that is about progress, not the whole request (the slow-network plan, WP1b): every byte
/// read from the answer or written to the request restarts the clock, so a 2 MB picture at 5 KB/s may take
/// minutes while a link that stopped moving is given up after <see cref="IdleFor"/> — before the headers
/// and also in the middle of the answer's body. The app's HttpClient uses
/// <see cref="Timeout.InfiniteTimeSpan"/> with this handler instead of a five-minute limit per request.
/// </summary>
public sealed class NoProgressHandler(HttpMessageHandler inner, TimeSpan? idle = null) : DelegatingHandler(inner)
{
    /// <summary>How long nothing may move before the request is dropped.</summary>
    public TimeSpan IdleFor { get; set; } = idle ?? TimeSpan.FromSeconds(90);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The clock lives as long as the answer's body: reading a big picture goes on after this
        // method returned, and that read must still restart the clock (the content disposes it).
        var idleFor = IdleFor;
        var clock = new Clock(idleFor);
        var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, clock.Token);
        if (request.Content is { } body) request.Content = new WatchedContent(body, clock, finished: null);
        try
        {
            var response = await base.SendAsync(request, both.Token).ConfigureAwait(false);
            response.Content = new WatchedContent(response.Content, clock, () =>
            {
                clock.Dispose();
                both.Dispose();
            });
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            clock.Dispose();
            both.Dispose();
            throw Stalled(idleFor);
        }
        catch
        {
            clock.Dispose();
            both.Dispose();
            throw;
        }
    }

    // Like HttpClient.Timeout: the stall is a TaskCanceledException with the TimeoutException inside,
    // so the places that catch TaskCanceledException for a timeout (B4) keep catching it.
    private static TaskCanceledException Stalled(TimeSpan idleFor) =>
        new($"nothing moved for {idleFor.TotalSeconds:0} s", new TimeoutException($"nothing moved for {idleFor.TotalSeconds:0} s"));

    /// <summary>The "nothing moved" deadline, pushed back on every byte.</summary>
    private sealed class Clock(TimeSpan idleFor) : IDisposable
    {
        private readonly CancellationTokenSource source = new(idleFor);

        public CancellationToken Token => source.Token;

        public void Touch()
        {
            try
            {
                source.CancelAfter(idleFor);
            }
            catch (ObjectDisposedException)
            {
                // the request already ended
            }
        }

        /// <summary>
        /// Runs one step of the body under the clock: a step that does not finish before the deadline
        /// is abandoned as a stall (<see cref="Stalled"/>) even if the stream under it ignores cancellation.
        /// </summary>
        public async Task<T> Guard<T>(Func<CancellationToken, Task<T>> step, CancellationToken cancel)
        {
            CancellationTokenSource linked;
            try
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, source.Token);
            }
            catch (ObjectDisposedException)
            {
                return await step(cancel).ConfigureAwait(false);
            }
            using (linked)
            {
                try
                {
                    // Bytes already here are progress, however late the clock says it is: a step
                    // after the deadline is still asked once, without the expired token.
                    var running = step(linked.IsCancellationRequested ? cancel : linked.Token);
                    if (running.IsCompletedSuccessfully) return running.Result;
                    return await running.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw Stalled(idleFor);
                }
            }
        }

        public void Dispose() => source.Dispose();
    }

    /// <summary>The same content, telling the clock whenever a chunk moves.</summary>
    private sealed class WatchedContent : HttpContent
    {
        private readonly HttpContent inner;
        private readonly Clock clock;
        private readonly Action? finished;

        public WatchedContent(HttpContent inner, Clock clock, Action? finished)
        {
            this.inner = inner;
            this.clock = clock;
            this.finished = finished;
            foreach (var header in inner.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel) =>
            clock.Guard(async token =>
            {
                await inner.CopyToAsync(new WatchedStream(stream, clock), token).ConfigureAwait(false);
                return true;
            }, cancel);

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        // Not guarded: a network answer hands its stream over at once (the reads below are guarded),
        // while a buffered content would fill itself here without telling the clock about its bytes.
        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancel) =>
            new WatchedStream(await inner.ReadAsStreamAsync(cancel).ConfigureAwait(false), clock);

        protected override bool TryComputeLength(out long length)
        {
            length = inner.Headers.ContentLength ?? 0;
            return inner.Headers.ContentLength.HasValue;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                finished?.Invoke();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A stream that reports every read or write, and gives up a read that waits past the clock.</summary>
    private sealed class WatchedStream(Stream inner, Clock clock) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            if (read > 0) clock.Touch();
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) =>
            ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            var read = await clock.Guard(token => inner.ReadAsync(buffer, token).AsTask(), cancel).ConfigureAwait(false);
            if (read > 0) clock.Touch();
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            clock.Touch();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) =>
            WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
        {
            await inner.WriteAsync(buffer, cancel).ConfigureAwait(false);
            clock.Touch();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancel) => inner.FlushAsync(cancel);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
