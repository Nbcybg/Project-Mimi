using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The speech client: audio on 200, the reason when not, the token on every call, and a limit of its own.</summary>
public class SpeechClientTests
{
    private sealed class Routes(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Last = request;
            if (request.Content is not null) Body = await request.Content.ReadAsStringAsync(cancel);
            return await handle(request, cancel);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static SpeechClient Client(HttpMessageHandler handler, TimeSpan? limit = null)
    {
        var client = new SpeechClient(new MimiApi(new HttpClient(handler), () => "http://localhost:8787", () => "t"));
        if (limit is not null) client.Limit = limit.Value;
        return client;
    }

    [Fact]
    public async Task An_answer_with_audio_comes_back_with_its_type_and_model()
    {
        var handler = new Routes((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
            response.Headers.Add("x-mimi-speech-model", "lab/voice");
            return Task.FromResult(response);
        });
        var result = await Client(handler).Synthesize("hello", agent: "mimi", voice: "v1");
        var audio = Assert.IsType<SpeechResult.Audio>(result);
        Assert.Equal([1, 2, 3], audio.Value.Bytes);
        Assert.Equal("audio/mpeg", audio.Value.ContentType);
        Assert.Equal("lab/voice", audio.Value.Model);
        // The token goes on every /api/ call, and only what was given is in the body.
        Assert.Equal("Bearer", handler.Last!.Headers.Authorization!.Scheme);
        Assert.Equal("t", handler.Last.Headers.Authorization.Parameter);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("hello", body.RootElement.GetProperty("text").GetString());
        Assert.Equal("mimi", body.RootElement.GetProperty("agent").GetString());
        Assert.Equal("v1", body.RootElement.GetProperty("voice").GetString());
        Assert.False(body.RootElement.TryGetProperty("model", out _));
    }

    [Fact]
    public async Task A_core_with_no_speech_model_is_told_apart_from_an_old_core()
    {
        var chosen = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.Conflict, """{"error":"No speech model is chosen","code":"no_speech_model"}""")))).Synthesize("hello");
        Assert.IsType<SpeechResult.NoModel>(chosen);
        var old = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.NotFound, """{"error":"not found"}""")))).Synthesize("hello");
        Assert.IsType<SpeechResult.NoModel>(old);
    }

    [Fact]
    public async Task A_conflict_that_is_not_about_a_missing_model_is_a_failure()
    {
        // Only a missing model (or no code at all, from an older core) is silent and remembered.
        var bare = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.Conflict, """{"error":"No speech model is chosen"}""")))).Synthesize("hello");
        Assert.IsType<SpeechResult.NoModel>(bare);
        var over = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.Conflict, """{"error":"The token budget is used up","code":"over_budget"}""")))).Synthesize("hello");
        var failed = Assert.IsType<SpeechResult.Failed>(over);
        Assert.Equal("The token budget is used up", failed.Message);
        var other = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.Conflict, """{"error":"The engine is busy","code":"speech_busy"}""")))).Synthesize("hello");
        Assert.Equal("The engine is busy", Assert.IsType<SpeechResult.Failed>(other).Message);
    }

    [Fact]
    public async Task A_refusal_of_the_engine_comes_back_with_its_reason()
    {
        var result = await Client(new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.BadGateway, """{"error":"The engine refused","code":"speech_failed"}""")))).Synthesize("hello");
        var failed = Assert.IsType<SpeechResult.Failed>(result);
        Assert.Equal("The engine refused", failed.Message);
    }

    [Fact]
    public async Task A_call_that_takes_too_long_gives_up()
    {
        var handler = new Routes(async (_, cancel) =>
        {
            await Task.Delay(5000, cancel);
            return Json(HttpStatusCode.OK, "{}");
        });
        var result = await Client(handler, TimeSpan.FromMilliseconds(100)).Synthesize("hello");
        var failed = Assert.IsType<SpeechResult.Failed>(result);
        Assert.NotEmpty(failed.Message);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_offline()
    {
        var handler = new Routes((_, _) => throw new HttpRequestException("connection refused"));
        Assert.IsType<SpeechResult.Offline>(await Client(handler).Synthesize("hello"));
    }

    [Fact]
    public async Task The_voices_of_a_model_come_Thai_first()
    {
        var handler = new Routes((request, _) =>
        {
            Assert.Equal("/api/speech/voices", request.RequestUri!.AbsolutePath);
            Assert.Contains("model=lab%2Fvoice", request.RequestUri.Query);
            Assert.Equal("t", request.Headers.Authorization!.Parameter);
            return Task.FromResult(Json(HttpStatusCode.OK, """{"model":"lab/voice","voices":[{"id":"en1","name":"English One","languages":["en"],"gender":"female"},{"id":"th1","name":"Thai One","languages":["th"],"gender":"male","description":"warm"},{"id":"th2","name":"Thai Two"}]}"""));
        });
        var voices = await Client(handler).Voices("lab/voice");
        // Thai first; the rest keep the core's order (a voice that lists no language cannot be known as Thai).
        Assert.Equal(["th1", "en1", "th2"], voices.Select(voice => voice.Id));
        Assert.Equal("male", voices[0].Gender);
        Assert.Equal("warm", voices[0].Description);
        Assert.Empty(voices[2].Languages);
    }

    [Fact]
    public async Task A_voice_list_that_fails_is_empty_so_the_id_can_be_typed()
    {
        var handler = new Routes((_, _) => Task.FromResult(Json(HttpStatusCode.NotFound, """{"error":"no"}""")));
        Assert.Empty(await Client(handler).Voices("lab/voice"));
    }
}
