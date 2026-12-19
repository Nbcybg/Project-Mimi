using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>The core's speech engine (SpeechClient), as the reader needs it.</summary>
public interface ISpeechSource
{
    Task<SpeechResult> Synthesize(string text, string? agent, SpeechStyle? style, string? voice, CancellationToken cancel);
}

/// <summary>Plays one piece of audio; completes when it has played to its end.</summary>
public interface ISpeechPlayer
{
    Task Play(byte[] audio, string contentType, CancellationToken cancel);
    void Stop();
}

/// <summary>The voices of Windows; completes when the text has been read.</summary>
public interface IWindowsVoice
{
    Task Speak(string text, SpeechStyle? style, CancellationToken cancel);
    void Stop();
}

/// <summary>
/// Reads an answer aloud piece by piece: asks the core for the next piece while the one before it plays
/// (one ahead, not all), and falls back to the Windows voice when the core has no speech model or fails
/// (for the rest of the answer when it fails midway). A new answer or <see cref="Stop"/> cancels the
/// requests and the playing at once, and no piece of the old answer starts afterwards. No speech model
/// is remembered until <see cref="SettingsChanged"/> so every answer does not ask again; a failure is
/// reported once per app run. All of it is tested without audio.
/// </summary>
public sealed class SpeechReader(ISpeechSource source, ISpeechPlayer player, IWindowsVoice voice, Action<string>? report = null)
{
    private readonly ISpeechSource source = source;
    private readonly ISpeechPlayer player = player;
    private readonly IWindowsVoice voice = voice;
    private readonly Action<string>? report = report;
    private readonly object gate = new();
    private CancellationTokenSource? running;
    private bool reading;
    private bool noModel;
    private bool reported;

    /// <summary>Whether an answer is being read now: true from <see cref="Say"/> until it is read, failed or stopped.</summary>
    public bool Reading
    {
        get
        {
            lock (gate) return reading;
        }
    }

    /// <summary>Reading started or ended (true = started). Raised off the UI thread; the app posts it there.</summary>
    public event Action<bool>? ReadingChanged;

    /// <summary>The settings changed (a model or voice may have been chosen): ask the core again.</summary>
    public void SettingsChanged() => noModel = false;

    /// <summary>Stops the requests and the sound now; nothing of the answer starts after this.</summary>
    public void Stop()
    {
        CancellationTokenSource? run;
        lock (gate)
        {
            run = running;
            running = null;
            SetReading(false);
        }
        if (run is null) return;
        // The run can no longer reach this source (running is null), so cancelling and disposing it here
        // cannot meet Run's own dispose: Run only disposes a source it still owns.
        try
        {
            run.Cancel();
        }
        finally
        {
            run.Dispose();
            player.Stop();
            voice.Stop();
        }
    }

    /// <summary>Reads <paramref name="text"/> aloud; a new answer replaces the one before it. The task ends when the answer has been read or stopped.</summary>
    public Task Say(string text, SpeechStyle? style = null, string? agent = null)
    {
        Stop();
        var pieces = SpeechChunks.Split(text);
        if (pieces.Count == 0) return Task.CompletedTask;
        var mine = new CancellationTokenSource();
        lock (gate) running = mine;
        SetReading(true);
        return Run(pieces, style, agent, mine);
    }

    private void SetReading(bool value)
    {
        lock (gate)
        {
            if (reading == value) return;
            reading = value;
            ReadingChanged?.Invoke(value);
        }
    }

    private async Task Run(IReadOnlyList<string> pieces, SpeechStyle? style, string? agent, CancellationTokenSource mine)
    {
        var token = mine.Token;
        CancellationTokenSource? ahead = null;
        try
        {
            if (noModel)
            {
                await ReadWithWindows(Rest(pieces, 0), style, token).ConfigureAwait(false);
                return;
            }
            Task<SpeechResult>? next = source.Synthesize(pieces[0], agent, style, null, token);
            for (var i = 0; i < pieces.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var result = await next!.ConfigureAwait(false);
                next = null;
                ahead?.Dispose();
                ahead = null;
                token.ThrowIfCancellationRequested();
                if (result is SpeechResult.Audio audio)
                {
                    // Fetched while this one plays, so the next sound is ready when this ends. It has a
                    // source of its own so the rest going to the Windows voice can cancel it (and not pay
                    // for a piece nobody will play).
                    if (i + 1 < pieces.Count)
                    {
                        ahead = CancellationTokenSource.CreateLinkedTokenSource(token);
                        next = source.Synthesize(pieces[i + 1], agent, style, null, ahead.Token);
                    }
                    try
                    {
                        await player.Play(audio.Value.Bytes, audio.Value.ContentType, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        ahead?.Cancel();
                        Report(new SpeechResult.Failed(error.Message));
                        await ReadWithWindows(Rest(pieces, i), style, token).ConfigureAwait(false);
                        return;
                    }
                }
                else
                {
                    ahead?.Cancel();
                    if (result is SpeechResult.NoModel) noModel = true;
                    else Report(result);
                    await ReadWithWindows(Rest(pieces, i), style, token).ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped, or a new answer took over: nothing more is said.
        }
        catch (Exception error)
        {
            Report(new SpeechResult.Failed(error.Message));
        }
        finally
        {
            ahead?.Cancel();
            ahead?.Dispose();
            Finish(mine);
        }
    }

    /// <summary>Ends this run: it disposes its source only if no <see cref="Stop"/> took it over first (Stop disposes that one itself).</summary>
    private void Finish(CancellationTokenSource mine)
    {
        lock (gate)
        {
            if (!ReferenceEquals(running, mine)) return;
            running = null;
            if (reading)
            {
                reading = false;
                ReadingChanged?.Invoke(false);
            }
        }
        mine.Dispose();
    }

    private static string Rest(IReadOnlyList<string> pieces, int from) => string.Join(" ", pieces.Skip(from));

    private async Task ReadWithWindows(string text, SpeechStyle? style, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        token.ThrowIfCancellationRequested();
        await voice.Speak(text, style, token).ConfigureAwait(false);
    }

    private void Report(SpeechResult result)
    {
        if (reported) return;
        var message = result switch
        {
            SpeechResult.Offline => Loc.T("speech.offline"),
            SpeechResult.Failed failed => failed.Message,
            _ => "",
        };
        if (message.Length == 0) return;
        reported = true;
        report?.Invoke(message);
    }
}
