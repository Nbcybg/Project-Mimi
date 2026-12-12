using System.Net;
using System.Text;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>WP1e on the client: a file goes up in chunks, asks the core what it kept after a drop, and goes on; an older core still gets the one POST.</summary>
public class UploadResumeTests
{
    private const string Attachment = """{"id":"a1","kind":"file","name":"f.bin","mime":"application/octet-stream","size":10}""";

    private sealed class Routes(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            lock (Calls) Calls.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return handle(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static MimiApi Api(HttpMessageHandler handler) =>
        new(new HttpClient(handler), () => "http://localhost:8787", () => "t");

    [Fact]
    public async Task A_dropped_chunk_goes_on_from_what_the_core_has()
    {
        var attempts = 0;
        var read = new List<byte>();
        var handler = new Routes(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/upload/begin") return Json(HttpStatusCode.OK, """{"id":"u1","offset":2,"chunkSize":65536,"maxChunk":262144}""");
            if (request.Method == HttpMethod.Get && path == "/api/upload/u1") return Json(HttpStatusCode.OK, """{"received":2}""");
            if (request.Method == HttpMethod.Put && path == "/api/upload/u1")
            {
                Assert.Equal("2", request.RequestUri.Query.TrimStart('?').Split('=')[1]);
                var body = await request.Content!.ReadAsByteArrayAsync();
                lock (read) read.AddRange(body);
                attempts++;
                if (attempts == 1) throw new HttpRequestException("the link dropped");
                return Json(HttpStatusCode.OK, Attachment);
            }
            return Json(HttpStatusCode.NotFound, """{"error":"no"}""");
        });
        using var content = new MemoryStream([0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        var progress = new List<MimiApi.UploadProgress>();
        var file = await Api(handler).Upload(content, "f.bin", "application/octet-stream", progress: new Progress<MimiApi.UploadProgress>(progress.Add));

        Assert.Equal("a1", file.Id);
        // The first try sent 2..9 and was lost; the second sent exactly the same bytes again.
        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9, 2, 3, 4, 5, 6, 7, 8, 9], read);
        await Wait.Until(() => progress.Count > 0 && progress[^1].Sent == 10);
        Assert.Equal(10, progress[^1].Total);
    }

    /// <summary>A small core with the API 3 routes (api-versioning.md), holding the bytes it got.</summary>
    private sealed class ResumableCore
    {
        public List<byte> Stored { get; } = [];
        public int Begins;
        public bool LoseNextAnswer;
        public bool ForgetOnce;
        public List<int> ChunkSizes { get; } = [];
        public string? Deleted;

        public async Task<HttpResponseMessage> Handle(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            var id = $"u{Begins}";
            if (request.Method == HttpMethod.Post && path == "/api/upload/begin")
            {
                Begins++;
                Stored.Clear();
                return Json(HttpStatusCode.OK, $$"""{"id":"u{{Begins}}","offset":0,"chunkSize":262144,"maxChunk":1048576,"maxBytes":104857600,"name":"f.bin","mime":"application/octet-stream","size":null}""");
            }
            if (request.Method == HttpMethod.Delete)
            {
                Deleted = path;
                return Json(HttpStatusCode.OK, """{"ok":true}""");
            }
            if (path != $"/api/upload/{id}" && !path.StartsWith($"/api/upload/{id}/")) return Json(HttpStatusCode.NotFound, """{"error":"No such upload (it may have finished or expired)."}""");
            if (request.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, $$"""{"id":"{{id}}","offset":{{Stored.Count}},"chunkSize":262144,"maxChunk":1048576,"maxBytes":1,"size":null}""");
            if (request.Method == HttpMethod.Put)
            {
                if (ForgetOnce)
                {
                    ForgetOnce = false;
                    Begins += 10; // the old id is gone
                    return Json(HttpStatusCode.NotFound, """{"error":"No such upload (it may have finished or expired)."}""");
                }
                var offset = long.Parse(request.RequestUri.Query.Split("offset=")[1]);
                if (offset != Stored.Count) return Json(HttpStatusCode.Conflict, $$"""{"error":"offset","offset":{{Stored.Count}}}""");
                var body = await request.Content!.ReadAsByteArrayAsync();
                ChunkSizes.Add(body.Length);
                Stored.AddRange(body);
                if (LoseNextAnswer)
                {
                    // The chunk got there, its answer did not.
                    LoseNextAnswer = false;
                    throw new HttpRequestException("the answer was lost");
                }
                return Json(HttpStatusCode.OK, $$"""{"id":"{{id}}","offset":{{Stored.Count}},"done":false}""");
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/finish"))
            {
                return Json(HttpStatusCode.OK, $$$"""{"done":true,"attachment":{"id":"a{{{Stored.Count}}}","kind":"file","name":"f.bin","mime":"application/octet-stream","size":{{{Stored.Count}}}}}""");
            }
            return Json(HttpStatusCode.NotFound, """{"error":"no"}""");
        }
    }

    private static MimiApi Quick(HttpMessageHandler handler)
    {
        var api = Api(handler);
        api.UploadBackoff = _ => TimeSpan.FromMilliseconds(5);
        return api;
    }

    private static byte[] Bytes(int count) => Enumerable.Range(0, count).Select(i => (byte)(i % 251)).ToArray();

    [Fact]
    public async Task A_chunk_that_arrived_without_its_answer_is_not_sent_twice()
    {
        var core = new ResumableCore { LoseNextAnswer = true };
        var data = Bytes(200_000);
        using var content = new MemoryStream(data);
        var file = await Quick(new Routes(core.Handle)).Upload(content, "f.bin", "application/octet-stream");
        // The core went on from what it had (409 / GET), so it holds the file once, byte for byte.
        Assert.Equal(data, core.Stored.ToArray());
        Assert.Equal($"a{data.Length}", file.Id);
        Assert.Equal(1, core.Begins);
    }

    [Fact]
    public async Task A_link_that_is_down_for_the_question_too_is_waited_out()
    {
        // Found through slow-link: the proxy went away mid-upload, and the "what do you have?" GET
        // failed on the same dead link and ended the upload. Now both are tried again.
        var core = new ResumableCore();
        var down = 0;
        var handler = new Routes(async request =>
        {
            if (request.Method == HttpMethod.Put && core.Stored.Count > 0 && down == 0) down = 1;
            if (down is > 0 and <= 4)
            {
                down++;
                throw new HttpRequestException("No connection could be made because the target machine actively refused it.");
            }
            return await core.Handle(request);
        });
        var data = Bytes(200_000);
        using var content = new MemoryStream(data);
        var file = await Quick(handler).Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal(data, core.Stored.ToArray());
        Assert.Equal($"a{data.Length}", file.Id);
        Assert.Contains(handler.Calls, call => call.StartsWith("GET /api/upload/u1"));
    }

    [Fact]
    public async Task Chunks_start_small_and_grow_on_a_fast_link()
    {
        var core = new ResumableCore();
        using var content = new MemoryStream(Bytes(900_000));
        await Quick(new Routes(core.Handle)).Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal(64 * 1024, core.ChunkSizes[0]);
        Assert.True(core.ChunkSizes.Max() > 64 * 1024);
        Assert.True(core.ChunkSizes.Max() <= 262_144);
    }

    [Fact]
    public async Task An_upload_the_core_forgot_begins_again()
    {
        var core = new ResumableCore { ForgetOnce = true };
        var data = Bytes(100_000);
        using var content = new MemoryStream(data);
        var file = await Quick(new Routes(core.Handle)).Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal(data, core.Stored.ToArray());
        Assert.True(core.Begins >= 2);
        Assert.Equal($"a{data.Length}", file.Id);
    }

    [Fact]
    public async Task A_core_that_says_it_cannot_resume_gets_the_one_post_without_asking()
    {
        var handler = new Routes(request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/upload"
            ? Json(HttpStatusCode.OK, Attachment)
            : Json(HttpStatusCode.NotFound, """{"error":"no"}""")));
        var api = Api(handler);
        api.ServerCaps = new HashSet<string>(); // a welcome without caps: a core before API 3
        using var content = new MemoryStream(Bytes(10));
        await api.Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal(["POST /api/upload?name=f.bin"], handler.Calls);
    }

    /// <summary>A chunk whose link stalls: the first PUT hangs until the no-progress clock gives up (B4).</summary>
    private sealed class StallOnce : HttpMessageHandler
    {
        public int Puts;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/upload/begin")
                return Json(HttpStatusCode.OK, """{"id":"u1","offset":0,"chunkSize":65536,"maxChunk":262144}""");
            if (request.Method == HttpMethod.Get && path == "/api/upload/u1")
                return Json(HttpStatusCode.OK, """{"received":0}""");
            if (request.Method == HttpMethod.Put && path == "/api/upload/u1")
            {
                if (++Puts == 1) await Task.Delay(5000, cancel); // the stall: only the clock ends this
                return Json(HttpStatusCode.OK, Attachment);
            }
            return Json(HttpStatusCode.NotFound, """{"error":"no"}""");
        }
    }

    [Fact]
    public async Task A_chunk_that_stalls_is_tried_again_because_a_stall_is_transient()
    {
        // B4: the stall now surfaces as a TaskCanceledException (with a TimeoutException inside);
        // the upload's retry must still treat it as transient and go on from the core's offset.
        var stall = new StallOnce();
        var http = new HttpClient(new NoProgressHandler(stall, TimeSpan.FromMilliseconds(100))) { Timeout = Timeout.InfiniteTimeSpan };
        var api = new MimiApi(http, () => "http://localhost:8787", () => "t") { UploadBackoff = _ => TimeSpan.FromMilliseconds(5) };
        using var content = new MemoryStream([0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        var file = await api.Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal("a1", file.Id);
        Assert.Equal(2, stall.Puts);
    }

    [Fact]
    public async Task A_cancelled_upload_tells_the_core_to_drop_the_pieces()
    {
        var core = new ResumableCore();
        using var cancel = new CancellationTokenSource();
        var handler = new Routes(async request =>
        {
            if (request.Method == HttpMethod.Put) cancel.Cancel(); // the person pressed cancel during the first chunk
            return await core.Handle(request);
        });
        using var content = new MemoryStream(Bytes(300_000));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Quick(handler).Upload(content, "f.bin", "application/octet-stream", cancel: cancel.Token));
        await Wait.Until(() => core.Deleted == "/api/upload/u1");
    }

    [Fact]
    public async Task An_older_core_without_the_chunked_route_gets_the_one_post()
    {
        var whole = "";
        var handler = new Routes(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/upload/begin") return Json(HttpStatusCode.NotFound, """{"error":"not found"}""");
            if (request.Method == HttpMethod.Post && path == "/api/upload")
            {
                whole = Encoding.UTF8.GetString(await request.Content!.ReadAsByteArrayAsync());
                return Json(HttpStatusCode.OK, Attachment);
            }
            return Json(HttpStatusCode.NotFound, """{"error":"no"}""");
        });
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));
        var file = await Api(handler).Upload(content, "f.bin", "application/octet-stream");
        Assert.Equal("a1", file.Id);
        Assert.Equal("0123456789", whole);
        Assert.Contains("POST /api/upload?name=f.bin", handler.Calls);
    }
}
