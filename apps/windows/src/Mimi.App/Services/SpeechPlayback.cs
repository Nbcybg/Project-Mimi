using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Mimi.App.Services;

/// <summary>
/// Plays speech with one <see cref="MediaPlayer"/>: a piece of the core's audio or the Windows voice, to
/// its end, or until it is stopped. Starting and stopping take the same lock, so no sound starts after
/// <see cref="Stop"/> returned.
/// </summary>
internal sealed class SpeechPlayback : IDisposable
{
    private readonly MediaPlayer player = new();
    private readonly object gate = new();

    /// <summary>Audio bytes as a stream ready to play (the caller disposes it).</summary>
    public static async Task<InMemoryRandomAccessStream> StreamOf(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    /// <summary>Plays the stream to its end; throws when the player fails or <paramref name="cancel"/> is pressed.</summary>
    public async Task Play(IRandomAccessStream stream, string contentType, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var source = MediaSource.CreateFromStream(stream, contentType);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ended(MediaPlayer sender, object args) => done.TrySetResult(true);
        void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => done.TrySetException(new InvalidOperationException(args.ErrorMessage));
        player.MediaEnded += Ended;
        player.MediaFailed += Failed;
        try
        {
            using (cancel.Register(() =>
            {
                lock (gate) player.Pause();
                done.TrySetCanceled(cancel);
            }))
            {
                lock (gate)
                {
                    // A stop that came first wins: this piece never starts.
                    if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
                    player.Source = source;
                    player.Play();
                }
                await done.Task;
            }
        }
        finally
        {
            player.MediaEnded -= Ended;
            player.MediaFailed -= Failed;
            lock (gate) player.Source = null;
        }
    }

    /// <summary>Silences what plays now; nothing starts after this.</summary>
    public void Stop()
    {
        lock (gate) player.Pause();
    }

    public void Dispose() => player.Dispose();
}
