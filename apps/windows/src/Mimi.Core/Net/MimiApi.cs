using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Net;

/// <summary>A refusal of the server, with its own message (<c>{"error": …}</c>, api-contract.md 0).</summary>
public sealed class MimiHttpException(HttpStatusCode status, string message, bool twoFactor = false) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    /// <summary>The password was right, the account wants its authenticator code (auth-and-session.md 3.1).</summary>
    public bool TwoFactor { get; } = twoFactor;
}

/// <summary>
/// The HTTP side of the core / gateway (docs/native/api-contract.md part A). Every <c>/api/*</c>
/// request carries the Bearer token; there are no cookies.
/// </summary>
public sealed class MimiApi(HttpClient http, Func<string?> server, Func<string?> token)
{
    public HttpClient Http => http;

    public string Base => server() ?? throw new InvalidOperationException("no server");

    /// <summary>A path the server gave (e.g. <c>/api/files/12</c>) made absolute.</summary>
    public Uri Absolute(string path) => new(new Uri(Base), path);

    private HttpRequestMessage Request(HttpMethod method, string path, bool auth = true)
    {
        var request = new HttpRequestMessage(method, Absolute(path));
        var value = token();
        if (auth && !string.IsNullOrEmpty(value)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value);
        return request;
    }

    /// <summary>Adds the token to a request built elsewhere (the audio stream, images).</summary>
    public void Authorize(HttpRequestMessage request)
    {
        var value = token();
        if (!string.IsNullOrEmpty(value)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value);
    }

    private static async Task<MimiHttpException> Failure(HttpResponseMessage response, CancellationToken cancel)
    {
        var body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        ErrorBody? error = null;
        try
        {
            error = JsonSerializer.Deserialize<ErrorBody>(body, MimiJson.Options);
        }
        catch (JsonException)
        {
        }
        var message = string.IsNullOrWhiteSpace(error?.Error) ? $"HTTP {(int)response.StatusCode}" : error!.Error;
        return new MimiHttpException(response.StatusCode, message, error?.TwoFactor ?? false);
    }

    private async Task<T> Send<T>(HttpRequestMessage request, CancellationToken cancel)
    {
        using (request)
        using (var response = await http.SendAsync(request, cancel).ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode) throw await Failure(response, cancel).ConfigureAwait(false);
            return (await response.Content.ReadFromJsonAsync<T>(MimiJson.Options, cancel).ConfigureAwait(false))!;
        }
    }

    private Task<T> Get<T>(string path, CancellationToken cancel) => Send<T>(Request(HttpMethod.Get, path), cancel);

    private Task<T> Post<T>(string path, object? body, CancellationToken cancel, bool auth = true)
    {
        var request = Request(HttpMethod.Post, path, auth);
        request.Content = JsonContent.Create(body ?? new { }, options: MimiJson.Options);
        return Send<T>(request, cancel);
    }

    // ---------- connecting (auth-and-session.md) ----------

    /// <summary><c>GET /health</c> of any server address, before one is chosen.</summary>
    public async Task<Health> Health(string address, CancellationToken cancel = default)
    {
        using var response = await http.GetAsync(new Uri(new Uri(address), "/health"), cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new MimiHttpException(response.StatusCode, Loc.T("connect.not_a_mimi_server"));
        return (await response.Content.ReadFromJsonAsync<Health>(MimiJson.Options, cancel).ConfigureAwait(false)) ?? new Health();
    }

    public Task<LoginResponse> Login(LoginRequest login, CancellationToken cancel = default) => Post<LoginResponse>("/auth/login", login, cancel, auth: false);

    /// <summary>Ends a gateway session; offline is fine (the session lapses by itself).</summary>
    public async Task Logout(string sessionToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Absolute("/auth/logout"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionToken);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var _ = await http.SendAsync(request, cancel.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
        }
    }

    /// <summary>Checks a token of a single core (no login endpoint there): 401 = wrong.</summary>
    public Task<WidgetView> Widget(CancellationToken cancel = default) => Get<WidgetView>("/api/widget", cancel);

    // ---------- chat files (A.3, A.4) ----------

    /// <summary>How far an upload is (for the progress line of a file on a slow link).</summary>
    public sealed record UploadProgress(long Sent, long Total)
    {
        public double Fraction => Total > 0 ? (double)Sent / Total : 0;
    }

    /// <summary>
    /// What the core said it can do in this connection's <c>welcome.caps</c> (realtime.md §9.1); null
    /// until a welcome came. A core without the list (before API 3) gets the old requests at once.
    /// </summary>
    public IReadOnlySet<string>? ServerCaps { get; set; }

    /// <summary>
    /// Uploads a file. When the core has the resumable endpoints (API 3, api-versioning.md) it goes in
    /// chunks and picks up after a dropped link; an older core gets the one POST it has always had. The
    /// stream is left where it was when it can seek; one that cannot is read once into memory.
    /// </summary>
    public async Task<AttachmentView> Upload(Stream content, string name, string mime, string? caption = null, CancellationToken cancel = default, IProgress<UploadProgress>? progress = null)
    {
        var start = content.CanSeek ? content.Position : 0;
        if (!content.CanSeek)
        {
            var buffered = new MemoryStream();
            await content.CopyToAsync(buffered, cancel).ConfigureAwait(false);
            buffered.Position = 0;
            content = buffered;
            start = 0;
        }
        var total = content.Length - start;
        if (total > 0 && (ServerCaps is null || ServerCaps.Contains("upload-resume")))
        {
            // A core that says nothing about caps yet (no welcome) is asked; a 404 means "old core".
            for (var restart = 0; restart < 3; restart++)
            {
                if (await Begin(name, mime, caption, total, cancel).ConfigureAwait(false) is not { } begun) break;
                var done = await UploadChunks(begun, content, start, total, mime, cancel, progress).ConfigureAwait(false);
                if (done is not null) return done;
                // The core forgot the upload (expired after 30 min, or restarted): start it again.
            }
        }
        content.Position = start;
        return await UploadWhole(content, name, mime, caption, cancel).ConfigureAwait(false);
    }

    private sealed record Begun(string Id, long Offset, int Chunk, int MaxChunk);

    /// <summary><c>POST /api/upload/begin</c> → <c>UploadSessionView</c>, or null from a core without it.</summary>
    private async Task<Begun?> Begin(string name, string mime, string? caption, long total, CancellationToken cancel)
    {
        JsonElement begin;
        try
        {
            begin = await Post<JsonElement>("/api/upload/begin", new { name, mime, caption, size = total }, cancel).ConfigureAwait(false);
        }
        catch (MimiHttpException error) when (error.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            return null; // a core before the resumable upload
        }
        if (Text(begin, "id") is not { Length: > 0 } id) return null;
        // The core says what a chunk may be (UploadSessionView.chunkSize / maxChunk).
        var suggested = NumberOf(begin, "chunkSize") ?? UploadChunk;
        var allowed = NumberOf(begin, "maxChunk") ?? suggested;
        var top = (int)Math.Clamp(Math.Min(suggested, allowed), 1, 1024 * 1024);
        return new Begun(id, Math.Clamp(OffsetOf(begin), 0, total), top, top);
    }

    private async Task<AttachmentView> UploadWhole(Stream content, string name, string mime, string? caption, CancellationToken cancel)
    {
        var request = Request(HttpMethod.Post, $"/api/upload?name={Uri.EscapeDataString(name)}");
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(string.IsNullOrEmpty(mime) ? "application/octet-stream" : mime);
        if (!string.IsNullOrEmpty(caption)) request.Headers.Add("X-Mimi-Caption", Uri.EscapeDataString(caption));
        return await Send<AttachmentView>(request, cancel).ConfigureAwait(false);
    }

    /// <summary>The core's recommended chunk when it says none (api-versioning.md: 64–256 KB).</summary>
    private const int UploadChunk = 256 * 1024;

    /// <summary>The first chunk: small enough to show progress and lose little at 3 KB/s (≈ 20 s).</summary>
    internal const int FirstChunk = 64 * 1024;

    /// <summary>Tries in a row without one chunk getting through, before the upload is given up (1 → 30 s apart, ≈ 2 min).</summary>
    internal const int UploadFailures = 8;

    /// <summary>The wait before the next try after a failed chunk; tests make it short.</summary>
    internal Func<int, TimeSpan> UploadBackoff { get; set; } = failures => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, failures - 1)));

    /// <summary>
    /// Sends the chunks from where the core is. Null when the core no longer knows the upload (404):
    /// the caller begins again. Every chunk that gets through resets the failure count, so a slow link
    /// that keeps moving is never given up.
    /// </summary>
    private async Task<AttachmentView?> UploadChunks(Begun begun, Stream content, long start, long total, string mime, CancellationToken cancel, IProgress<UploadProgress>? progress)
    {
        var id = Uri.EscapeDataString(begun.Id);
        var offset = begun.Offset;
        // Start small and grow while chunks go fast: a fast link soon sends the core's size.
        var chunk = Math.Min(FirstChunk, begun.MaxChunk);
        progress?.Report(new UploadProgress(offset, total));
        var buffer = new byte[Math.Min(begun.MaxChunk, (int)Math.Max(1, total))];
        var failures = 0;
        // After a failed chunk the core is asked what it kept before the next one; that question
        // may fail on the same dead link, so it lives inside the retry like the chunk itself.
        var unsure = false;
        try
        {
            while (offset < total)
            {
                var started = DateTime.UtcNow;
                var read = 0;
                try
                {
                    if (unsure)
                    {
                        if (await Uploaded(id, cancel).ConfigureAwait(false) is not { } kept) return null;
                        offset = Math.Clamp(kept, 0, total);
                        unsure = false;
                        progress?.Report(new UploadProgress(offset, total));
                        if (offset >= total) break;
                    }
                    content.Position = start + offset;
                    read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(Math.Min(chunk, buffer.Length), total - offset)), cancel).ConfigureAwait(false);
                    if (read <= 0) throw new EndOfStreamException("the upload stream ended early");
                    using var request = Request(HttpMethod.Put, $"/api/upload/{id}?offset={offset}");
                    request.Content = new ByteArrayContent(buffer, 0, read);
                    request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound) return null;
                    if (response.StatusCode == HttpStatusCode.Conflict)
                    {
                        // The core has a different amount than we thought (a chunk got there but its
                        // answer did not): go on from the core's offset.
                        var conflict = Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
                        offset = Math.Clamp(NumberOf(conflict, "offset") ?? await Uploaded(id, cancel).ConfigureAwait(false) ?? 0, 0, total);
                        progress?.Report(new UploadProgress(offset, total));
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) throw await Failure(response, cancel).ConfigureAwait(false);
                    var answer = Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
                    offset = Math.Clamp(NumberOf(answer, "offset") ?? offset + read, 0, total);
                    failures = 0;
                    progress?.Report(new UploadProgress(offset, total));
                    if (AttachmentOf(answer) is { } finished) return finished;
                    if (read == chunk && DateTime.UtcNow - started < TimeSpan.FromSeconds(2)) chunk = Math.Min(chunk * 2, begun.MaxChunk);
                }
                catch (Exception error) when (!cancel.IsCancellationRequested && Transient(error))
                {
                    // The link dropped halfway: wait, ask the core what it kept, go on from there.
                    failures++;
                    if (failures >= UploadFailures) throw;
                    chunk = Math.Min(FirstChunk, begun.MaxChunk);
                    unsure = true;
                    await Task.Delay(UploadBackoff(failures), cancel).ConfigureAwait(false);
                }
            }
            // All the bytes are there and the last answer had no file (the core did not know the size).
            while (true)
            {
                try
                {
                    var finish = await Send<JsonElement>(Request(HttpMethod.Post, $"/api/upload/{id}/finish"), cancel).ConfigureAwait(false);
                    if (AttachmentOf(finish) is { } done) return done;
                    throw new MimiHttpException(HttpStatusCode.InternalServerError, $"upload {begun.Id} finished without a file");
                }
                catch (MimiHttpException error) when (error.Status == HttpStatusCode.NotFound)
                {
                    return null; // forgotten (or finished by a last chunk whose answer was lost): begin again
                }
                catch (Exception error) when (!cancel.IsCancellationRequested && Transient(error))
                {
                    failures++;
                    if (failures >= UploadFailures) throw;
                    await Task.Delay(UploadBackoff(failures), cancel).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The person cancelled: the core may drop the pieces now instead of in 30 minutes.
            _ = Forget(id);
            throw;
        }
    }

    /// <summary>A failure worth one more try: the link, a proxy in between, the core restarting.</summary>
    private static bool Transient(Exception error) => error switch
    {
        EndOfStreamException => false,
        HttpRequestException or IOException or TimeoutException or TaskCanceledException => true,
        MimiHttpException http => (int)http.Status is 408 or 429 or >= 500 and not 507,
        _ => false,
    };

    private async Task Forget(string id)
    {
        try
        {
            using var request = Request(HttpMethod.Delete, $"/api/upload/{id}");
            using var response = await http.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TimeoutException or TaskCanceledException or InvalidOperationException)
        {
            // the core drops it by itself after 30 minutes
        }
    }

    /// <summary>How many bytes of this upload the core has, or null when it no longer knows it (404).</summary>
    private async Task<long?> Uploaded(string id, CancellationToken cancel)
    {
        try
        {
            return OffsetOf(await UploadState(id, cancel).ConfigureAwait(false));
        }
        catch (MimiHttpException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private Task<JsonElement> UploadState(string id, CancellationToken cancel) =>
        Send<JsonElement>(Request(HttpMethod.Get, $"/api/upload/{id}"), cancel);

    private static JsonElement Parse(string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? Text(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? NumberOf(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static long OffsetOf(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return 0;
        foreach (var key in (string[])["received", "offset", "bytes", "uploaded"])
        {
            if (json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        }
        if (json.TryGetProperty("upload", out var nested) && nested.ValueKind == JsonValueKind.Object) return OffsetOf(nested);
        return 0;
    }

    private static AttachmentView? AttachmentOf(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in (string[])["attachment", "file"])
        {
            if (json.TryGetProperty(key, out var nested)) return AttachmentOf(nested);
        }
        if (!json.TryGetProperty("id", out _) || !json.TryGetProperty("name", out _)) return null;
        return MimiJson.Decode<AttachmentView>(json);
    }

    public async Task<byte[]> Bytes(string path, CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, path);
        using var response = await http.SendAsync(request, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await Failure(response, cancel).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>Any request with a raw body (pictures, models, files) or none; answers the JSON the server sends (or null).</summary>
    public async Task<JsonElement> SendBody(HttpMethod method, string path, Stream? body = null, string? contentType = null, CancellationToken cancel = default)
    {
        using var request = Request(method, path);
        if (body is not null)
        {
            request.Content = new StreamContent(body);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
        }
        using var response = await http.SendAsync(request, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await Failure(response, cancel).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        try
        {
            return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>POST of a JSON body to any route (2FA, password); the server's JSON answer.</summary>
    public Task<JsonElement> PostJson(string path, object body, CancellationToken cancel = default) => Post<JsonElement>(path, body, cancel);

    public static string FilePath(string attachmentId) => $"/api/files/{Uri.EscapeDataString(attachmentId)}";

    public static string AgentImagePath(string agent, string kind, string stamp, int? width = null) =>
        ImageRequest.AtWidth($"/api/agent-image/{Uri.EscapeDataString(agent)}/{kind}?v={Uri.EscapeDataString(stamp)}", width);

    // ---------- notifications (A.6, A.6.2) ----------

    /// <summary>Which push services work from this server and the WNS remote id (<c>GET /api/push/info</c>); a server without it: none.</summary>
    public async Task<PushInfo> PushInfo(CancellationToken cancel = default)
    {
        try
        {
            return await Get<PushInfo>("/api/push/info", cancel).ConfigureAwait(false);
        }
        catch (MimiHttpException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return new PushInfo();
        }
    }

    /// <summary>This computer's WNS channel (push-and-background.md 2.2); true when the server can push to it.</summary>
    public async Task<bool> RegisterWns(string channel, string label, string appVersion, CancellationToken cancel = default)
    {
        var reply = await Post<JsonElement>("/api/push/register", new { platform = "wns", token = channel, label, appVersion }, cancel).ConfigureAwait(false);
        return reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("delivering", out var delivering) && delivering.ValueKind == JsonValueKind.True;
    }

    public Task<JsonElement> UnregisterPush(string token, CancellationToken cancel = default) => Post<JsonElement>("/api/push/unregister", new { token }, cancel);

    public Task<List<NotificationSyncItem>> NotificationsAfter(long afterId, CancellationToken cancel = default) =>
        Get<List<NotificationSyncItem>>($"/api/notifications?afterId={afterId}", cancel);

    public Task<JsonElement> AnswerPermission(string requestId, bool allow, string scope = "once", CancellationToken cancel = default) =>
        Post<JsonElement>($"/api/permissions/{Uri.EscapeDataString(requestId)}", allow ? new { allow, scope } : (object)new { allow }, cancel);

    /// <summary>A request for a range of bytes of a file, with the token (media.md 1.3).</summary>
    public HttpRequestMessage RangeRequest(Uri url, long from, long? to)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        Authorize(request);
        request.Headers.Range = new RangeHeaderValue(from, to);
        return request;
    }
}
