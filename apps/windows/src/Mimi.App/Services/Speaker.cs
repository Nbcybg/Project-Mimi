using System.Text.Json;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;
using Windows.Media.SpeechSynthesis;

namespace Mimi.App.Services;

/// <summary>
/// Reads answers aloud (feature-inventory #20): first with the core's speech engine (the chosen model and
/// voice), and with the voices of Windows when the core has no speech model or fails. Windows uses a Thai
/// voice when it has one (Settings → Time &amp; language → Speech). A new answer or Stop cuts the last one.
/// </summary>
internal sealed class Speaker : IDisposable, ISpeechPlayer, IWindowsVoice
{
    private readonly MimiSession session;
    private readonly SpeechPlayback playback = new();
    private readonly SpeechSynthesizer synthesizer = new();
    private readonly SpeechReader reader;
    /// <summary>One sound at a time: a piece of the core and the Windows voice never fight over the player.</summary>
    private readonly SemaphoreSlim playing = new(1, 1);

    /// <param name="report">A failure worth a line on screen (the reader calls it at most once per app run).</param>
    public Speaker(MimiSession session, Action<string> report)
    {
        this.session = session;
        reader = new SpeechReader(new CoreVoice(new SpeechClient(session.Api)), this, this, report);
        session.Raw += OnRaw;
        var thai = SpeechSynthesizer.AllVoices.FirstOrDefault(voice => voice.Language.StartsWith("th", StringComparison.OrdinalIgnoreCase));
        if (thai is not null) synthesizer.Voice = thai;
    }

    /// <summary>True when Windows has a Thai voice; otherwise Thai text is read by the default voice (badly).</summary>
    public bool HasThai => synthesizer.Voice.Language.StartsWith("th", StringComparison.OrdinalIgnoreCase);

    /// <summary>A model or voice may have been chosen: the core is asked again next time.</summary>
    private void OnRaw(string type, JsonElement json)
    {
        if (type == "settings") reader.SettingsChanged();
    }

    /// <summary>
    /// Reads <paramref name="text"/> aloud; a new answer replaces the one before it. The core resolves the
    /// speech model and voice from the agent (or the defaults) and from the settings.
    /// </summary>
    public void Say(string text, SpeechStyle? style, string? agent)
    {
        var parsed = Speech.Parse(text);
        _ = reader.Say(parsed.Text, style ?? parsed.Speech, agent);
    }

    /// <summary>Stops the answer being read, at once.</summary>
    public void Stop() => reader.Stop();

    /// <summary>Whether an answer is being read now.</summary>
    public bool Reading => reader.Reading;

    /// <summary>Reading started or ended (true = started); raised off the UI thread.</summary>
    public event Action<bool>? ReadingChanged
    {
        add => reader.ReadingChanged += value;
        remove => reader.ReadingChanged -= value;
    }

    // ---------- the core's audio ----------

    Task ISpeechPlayer.Play(byte[] audio, string contentType, CancellationToken cancel) => PlayBytes(audio, contentType, cancel);

    private async Task PlayBytes(byte[] audio, string contentType, CancellationToken cancel)
    {
        await playing.WaitAsync(cancel);
        try
        {
            using var stream = await SpeechPlayback.StreamOf(audio);
            await playback.Play(stream, contentType, cancel);
        }
        finally
        {
            playing.Release();
        }
    }

    // ---------- the Windows voice ----------

    Task IWindowsVoice.Speak(string text, SpeechStyle? style, CancellationToken cancel) => SpeakWindows(text, style, cancel);

    private async Task SpeakWindows(string text, SpeechStyle? style, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var plain = MessageFormat.Preview(text, 4000);
        if (plain.Length == 0) return;
        synthesizer.Options.SpeakingRate = Math.Clamp(style?.Speed ?? 1.0, 0.5, 2.0);
        using var stream = await synthesizer.SynthesizeTextToStreamAsync(plain);
        await playing.WaitAsync(cancel);
        try
        {
            await playback.Play(stream, stream.ContentType, cancel);
        }
        finally
        {
            playing.Release();
        }
    }

    void ISpeechPlayer.Stop() => playback.Stop();

    void IWindowsVoice.Stop() => playback.Stop();

    /// <summary>The core's speech engine as the reader's source (the reader needs only these five values).</summary>
    private sealed class CoreVoice(SpeechClient client) : ISpeechSource
    {
        public Task<SpeechResult> Synthesize(string text, string? agent, SpeechStyle? style, string? voice, CancellationToken cancel) =>
            client.Synthesize(text, agent, style, voice, cancel: cancel);
    }

    public void Dispose()
    {
        session.Raw -= OnRaw;
        reader.Stop();
        playing.Dispose();
        playback.Dispose();
        synthesizer.Dispose();
    }
}
