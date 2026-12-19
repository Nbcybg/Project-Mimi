using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Net;

/// <summary>One synthesized piece: the audio bytes, what they are, and the speech model that made them.</summary>
public sealed record SpeechAudio(byte[] Bytes, string ContentType, string Model);

/// <summary>What came of asking the core to speak: the audio, or why there is none.</summary>
public abstract record SpeechResult
{
    public sealed record Audio(SpeechAudio Value) : SpeechResult;

    /// <summary>No speech model is chosen (or the core is older than the speech API).</summary>
    public sealed record NoModel : SpeechResult;

    /// <summary>The engine refused or failed; <paramref name="Message"/> says why.</summary>
    public sealed record Failed(string Message) : SpeechResult;

    /// <summary>The server could not be reached.</summary>
    public sealed record Offline : SpeechResult;
}

/// <summary>One voice an engine offers (<c>GET /api/speech/voices</c>).</summary>
public sealed record SpeechVoice(string Id, string Name, IReadOnlyList<string> Languages, string Gender = "", string Description = "", string PreviewUrl = "");

/// <summary>
/// The core's speech engine (docs/native/api-contract.md): text in, audio out, and the voices a model
/// offers. It uses the session's HttpClient, address and Bearer token like every other <c>/api/</c> call,
/// and gives each call a limit of its own so a stuck engine cannot hold reading aloud for ever.
/// </summary>
public sealed class SpeechClient(MimiApi api)
{
    /// <summary>How long one call may take (45 s, the contract's limit).</summary>
    public TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Asks the core to say <paramref name="text"/>. <paramref name="agent"/> lets the core use that
    /// agent's speech model and voice; <paramref name="model"/> and <paramref name="voice"/> name them
    /// directly (the "try this voice" button). A cancelled call throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<SpeechResult> Synthesize(string text, string? agent = null, SpeechStyle? style = null, string? voice = null, string? model = null, CancellationToken cancel = default)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        clock.CancelAfter(Limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, api.Absolute("/api/speech"));
            api.Authorize(request);
            request.Content = JsonContent.Create(new { text, agent, model, voice, style }, options: MimiJson.Options);
            using var response = await api.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, clock.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var (message, code) = await ReadError(response, clock.Token).ConfigureAwait(false);
                // An older core has no speech route (404). A 409 says why by its code: only a missing
                // model is silent and remembered; anything else (over budget, a failing engine) is shown.
                if (response.StatusCode == HttpStatusCode.NotFound) return new SpeechResult.NoModel();
                if (response.StatusCode == HttpStatusCode.Conflict && (code.Length == 0 || code == "no_speech_model")) return new SpeechResult.NoModel();
                return new SpeechResult.Failed(message);
            }
            var bytes = await response.Content.ReadAsByteArrayAsync(clock.Token).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "audio/mpeg";
            var made = response.Headers.TryGetValues("x-mimi-speech-model", out var values) ? values.FirstOrDefault() ?? "" : "";
            return new SpeechResult.Audio(new SpeechAudio(bytes, contentType, made));
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new SpeechResult.Failed(Loc.T("speech.took_too_long"));
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return new SpeechResult.Offline();
        }
    }

    /// <summary>
    /// The voices <paramref name="model"/> offers, Thai ones first. Empty when the list cannot be had
    /// (the form then lets the voice id be typed).
    /// </summary>
    public async Task<IReadOnlyList<SpeechVoice>> Voices(string model, CancellationToken cancel = default)
    {
        if (model.Length == 0) return [];
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        clock.CancelAfter(Limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, api.Absolute($"/api/speech/voices?model={Uri.EscapeDataString(model)}"));
            api.Authorize(request);
            using var response = await api.Http.SendAsync(request, clock.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return [];
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(MimiJson.Options, clock.Token).ConfigureAwait(false);
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("voices", out var array) || array.ValueKind != JsonValueKind.Array) return [];
            var voices = new List<SpeechVoice>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = Text(item, "id");
                if (id.Length == 0) continue;
                var languages = item.TryGetProperty("languages", out var listed) && listed.ValueKind == JsonValueKind.Array
                    ? listed.EnumerateArray().Where(language => language.ValueKind == JsonValueKind.String).Select(language => language.GetString()!).ToList()
                    : [];
                voices.Add(new SpeechVoice(id, Text(item, "name") is { Length: > 0 } name ? name : id, languages,
                    Text(item, "gender"), Text(item, "description"), Text(item, "previewUrl")));
            }
            // Thai first, the rest as the core sent them (OrderByDescending is stable).
            return voices.OrderByDescending(voice => voice.Languages.Any(language => language.StartsWith("th", StringComparison.OrdinalIgnoreCase))).ToList();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException or JsonException)
        {
            return [];
        }
    }

    private static string Text(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static async Task<(string Message, string Code)> ReadError(HttpResponseMessage response, CancellationToken cancel)
    {
        var body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var message = Text(root, "error");
            return (message.Length > 0 ? message : $"HTTP {(int)response.StatusCode}", Text(root, "code"));
        }
        catch (JsonException)
        {
            return ($"HTTP {(int)response.StatusCode}", "");
        }
    }
}
