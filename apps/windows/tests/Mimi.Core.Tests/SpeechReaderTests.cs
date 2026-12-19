using System.Text;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>
/// Reading aloud without audio: the order of the pieces, the fallback to the Windows voice, and what a new
/// answer or Stop does to the one before it.
/// </summary>
public class SpeechReaderTests
{
    private static readonly string Text = string.Concat(Enumerable.Repeat(
        "This is one sentence of the answer and it says a little. This is another sentence that also says something. And a third one follows it to make the answer longer. ", 6));

    private static IReadOnlyList<string> Pieces => SpeechChunks.Split(Text);

    private static SpeechResult Heard(string text) => new SpeechResult.Audio(new SpeechAudio(Encoding.UTF8.GetBytes(text), "audio/mpeg", "lab/tts"));

    private sealed class Source : ISpeechSource
    {
        public Func<string, CancellationToken, Task<SpeechResult>> Answer { get; set; } = (text, _) => Task.FromResult(Heard(text));
        public List<string> Asked { get; } = [];

        public Task<SpeechResult> Synthesize(string text, string? agent, SpeechStyle? style, string? voice, CancellationToken cancel)
        {
            lock (Asked) Asked.Add(text);
            return Answer(text, cancel);
        }
    }

    private sealed class Player : ISpeechPlayer
    {
        private readonly SemaphoreSlim one = new(1, 1);
        public Func<string, CancellationToken, Task>? OnPlay { get; set; }
        public List<string> Played { get; } = [];
        public int Stops;

        public async Task Play(byte[] audio, string contentType, CancellationToken cancel)
        {
            var text = Encoding.UTF8.GetString(audio);
            lock (Played) Played.Add(text);
            await one.WaitAsync(cancel);
            try
            {
                if (OnPlay is not null) await OnPlay(text, cancel);
            }
            finally
            {
                one.Release();
            }
        }

        public void Stop() => Interlocked.Increment(ref Stops);
    }

    private sealed class Windows : IWindowsVoice
    {
        public List<string> Spoken { get; } = [];

        public Task Speak(string text, SpeechStyle? style, CancellationToken cancel)
        {
            lock (Spoken) Spoken.Add(text);
            return Task.CompletedTask;
        }

        public void Stop()
        {
        }
    }

    [Fact]
    public async Task Pieces_play_in_order_and_only_the_next_one_is_fetched_while_one_plays()
    {
        var pieces = Pieces;
        Assert.True(pieces.Count >= 3);
        var source = new Source();
        var firstPlaying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player
        {
            OnPlay = (text, _) =>
            {
                if (text != pieces[0]) return Task.CompletedTask;
                firstPlaying.SetResult();
                return release.Task;
            },
        };
        var reader = new SpeechReader(source, player, new Windows());
        var reading = reader.Say(Text);
        await firstPlaying.Task;
        // The piece that plays is fetched, and the one after it, but not the rest.
        Assert.Equal([pieces[0], pieces[1]], source.Asked);
        release.SetResult();
        await reading;
        Assert.Equal(pieces, player.Played);
    }

    [Fact]
    public async Task A_first_piece_with_no_model_reads_everything_with_the_windows_voice_and_says_nothing_about_it()
    {
        var source = new Source { Answer = (_, _) => Task.FromResult<SpeechResult>(new SpeechResult.NoModel()) };
        var windows = new Windows();
        var reported = new List<string>();
        var reader = new SpeechReader(source, new Player(), windows, reported.Add);
        await reader.Say(Text);
        Assert.Single(source.Asked);
        Assert.Single(windows.Spoken);
        Assert.Contains("This is one sentence", windows.Spoken[0]);
        Assert.Contains("longer", windows.Spoken[0]);
        Assert.Empty(reported);
    }

    [Fact]
    public async Task A_later_piece_failing_reads_the_rest_with_the_windows_voice()
    {
        var pieces = Pieces;
        var calls = 0;
        var source = new Source { Answer = (text, _) => Task.FromResult(calls++ < 2 ? Heard(text) : (SpeechResult)new SpeechResult.Failed("The engine refused")) };
        var player = new Player();
        var windows = new Windows();
        var reported = new List<string>();
        var reader = new SpeechReader(source, player, windows, reported.Add);
        await reader.Say(Text);
        Assert.Equal(pieces.Take(2), player.Played);
        Assert.Single(windows.Spoken);
        Assert.Equal(string.Join(" ", pieces.Skip(2)), windows.Spoken[0]);
        Assert.Equal(["The engine refused"], reported);
    }

    [Fact]
    public async Task Stop_while_a_request_runs_starts_nothing_after_it()
    {
        var pieces = Pieces;
        static async Task<SpeechResult> Hang(CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            return Heard("late");
        }
        var source = new Source
        {
            Answer = (text, cancel) => text == pieces[1] ? Hang(cancel) : Task.FromResult(Heard(text)),
        };
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player
        {
            OnPlay = (text, _) =>
            {
                if (text != pieces[0]) return Task.CompletedTask;
                playing.SetResult();
                return release.Task;
            },
        };
        var reader = new SpeechReader(source, player, new Windows());
        var reading = reader.Say(Text);
        await playing.Task;
        await Wait.Until(() => { lock (source.Asked) return source.Asked.Count == 2; });
        reader.Stop();
        release.SetResult();
        await reading;
        Assert.Single(player.Played);
        Assert.DoesNotContain(pieces[1], player.Played);
        Assert.Equal(1, player.Stops);
    }

    [Fact]
    public async Task A_new_answer_replaces_the_old_one()
    {
        var pieces = Pieces;
        var source = new Source();
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        var player = new Player
        {
            OnPlay = (text, _) =>
            {
                if (!first) return Task.CompletedTask;
                first = false;
                playing.SetResult();
                return release.Task;
            },
        };
        var reader = new SpeechReader(source, player, new Windows());
        var old = reader.Say(Text);
        await playing.Task;
        var second = reader.Say("A short new answer.");
        release.SetResult();
        await second;
        await old;
        Assert.Equal("A short new answer.", player.Played[^1]);
        // Nothing of the old answer plays after the new one starts.
        Assert.Equal(2, player.Played.Count);
    }

    [Fact]
    public async Task Reading_is_true_from_Say_until_the_answer_is_read()
    {
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player
        {
            OnPlay = (_, _) =>
            {
                playing.SetResult();
                return release.Task;
            },
        };
        var reader = new SpeechReader(new Source(), player, new Windows());
        var seen = new List<bool>();
        reader.ReadingChanged += seen.Add;
        Assert.False(reader.Reading);
        var reading = reader.Say("A short answer.");
        Assert.True(reader.Reading);
        await playing.Task;
        release.SetResult();
        await reading;
        Assert.False(reader.Reading);
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public async Task Stop_ends_the_reading_and_says_so()
    {
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player
        {
            OnPlay = (_, _) =>
            {
                playing.SetResult();
                return release.Task;
            },
        };
        var reader = new SpeechReader(new Source(), player, new Windows());
        var seen = new List<bool>();
        reader.ReadingChanged += seen.Add;
        var reading = reader.Say(Text);
        await playing.Task;
        reader.Stop();
        Assert.False(reader.Reading);
        release.SetResult();
        await reading;
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public async Task The_piece_fetched_ahead_is_cancelled_when_the_rest_goes_to_the_windows_voice()
    {
        var pieces = Pieces;
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source
        {
            Answer = async (text, cancel) =>
            {
                if (text != pieces[1]) return Heard(text);
                try
                {
                    await Task.Delay(Timeout.Infinite, cancel);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
                return Heard(text);
            },
        };
        // The first piece cannot be played: the rest goes to the Windows voice.
        var player = new Player { OnPlay = (_, _) => throw new InvalidOperationException("cannot play") };
        var windows = new Windows();
        var reader = new SpeechReader(source, player, windows);
        await reader.Say(Text);
        // The next piece, already being fetched, is cancelled rather than left running (and paid for).
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(windows.Spoken);
    }

    [Fact]
    public async Task Stop_and_Say_exactly_as_a_reading_ends_never_throw_and_the_new_answer_is_read()
    {
        for (var round = 0; round < 200; round++)
        {
            var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new Player
            {
                OnPlay = (_, _) =>
                {
                    playing.TrySetResult();
                    return release.Task;
                },
            };
            var reader = new SpeechReader(new Source(), player, new Windows());
            var reading = reader.Say("A short answer.");
            await playing.Task;
            // Let the last piece end and stop in the same moment: whichever wins, nothing may throw.
            var stop = Task.Run(reader.Stop);
            release.SetResult();
            await Task.WhenAll(reading, stop);
            await reader.Say("Another answer.");
            Assert.Equal("Another answer.", player.Played[^1]);
        }
    }

    [Fact]
    public async Task A_failure_is_shown_once_per_app_run()
    {
        var source = new Source { Answer = (_, _) => Task.FromResult<SpeechResult>(new SpeechResult.Offline()) };
        var reported = new List<string>();
        var reader = new SpeechReader(source, new Player(), new Windows(), reported.Add);
        await reader.Say(Text);
        await reader.Say(Text);
        Assert.Equal(2, source.Asked.Count);
        Assert.Single(reported);
    }

    [Fact]
    public async Task No_model_is_remembered_until_the_settings_change()
    {
        var source = new Source { Answer = (_, _) => Task.FromResult<SpeechResult>(new SpeechResult.NoModel()) };
        var windows = new Windows();
        var reader = new SpeechReader(source, new Player(), windows);
        await reader.Say(Text);
        await reader.Say(Text);
        Assert.Single(source.Asked);
        Assert.Equal(2, windows.Spoken.Count);
        reader.SettingsChanged();
        await reader.Say(Text);
        Assert.Equal(2, source.Asked.Count);
    }
}
