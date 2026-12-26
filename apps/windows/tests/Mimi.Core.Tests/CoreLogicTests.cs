using System.Net;
using System.Text;
using System.Text.Json;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

public class SpeechAndFormatTests
{
    [Fact]
    public void A_direction_line_is_taken_off_and_read()
    {
        var parsed = Speech.Parse("[emotion: ยินดี][speed: 3]\nสวัสดีค่ะ");
        Assert.Equal("สวัสดีค่ะ", parsed.Text);
        Assert.Equal("ยินดี", parsed.Speech?.Emotion);
        Assert.Equal(2.0, parsed.Speech?.Speed);
        Assert.Equal("[link] text", Speech.Parse("[link] text").Text);
        // While streaming, a first line that may still become a direction line is held back.
        Assert.Equal("", Speech.Parse("[emotion: ยิน", live: true).Text);
    }

    [Fact]
    public void Text_is_split_like_the_web_does()
    {
        var blocks = MessageFormat.Blocks("ดู **ตัวหนา** กับ `code` และ *ยิ้ม* ที่ https://example.com/a @มิมิ\n```js\nlet x = 1\n```\nจบ");
        Assert.Equal(3, blocks.Count);
        var spans = Assert.IsType<Block.Paragraph>(blocks[0]).Spans;
        Assert.Contains(spans, span => span is Span.Bold { Value: "ตัวหนา" });
        Assert.Contains(spans, span => span is Span.Code { Value: "code" });
        Assert.Contains(spans, span => span is Span.Action { Value: "ยิ้ม" });
        Assert.Contains(spans, span => span is Span.Link { Url: "https://example.com/a" });
        Assert.Contains(spans, span => span is Span.Mention { Value: "@มิมิ" });
        Assert.Equal("let x = 1", Assert.IsType<Block.Code>(blocks[1]).Text);
        Assert.Equal("x จบ", MessageFormat.Preview("```x```จบ"));
    }

    [Fact]
    public void A_pipe_table_becomes_a_table_block()
    {
        var blocks = MessageFormat.Blocks("เทียบ\n| หัวข้อ | Tamiya | Academy |\n|---|:--:|---:|\n| สเกล | **1/72** และ 1/48 | 1/72 |\n| ราคา | 1,520 |\nต่อ");
        Assert.Equal(3, blocks.Count);
        Assert.IsType<Block.Paragraph>(blocks[0]);
        var table = Assert.IsType<Block.Table>(blocks[1]);
        Assert.Equal(3, table.Header.Count);
        Assert.Equal(2, table.Rows.Count);
        Assert.Contains(table.Rows[0][1], span => span is Span.Bold { Value: "1/72" });
        // A short row is padded to the header, so the grid never has a hole.
        Assert.All(table.Rows, row => Assert.Equal(3, row.Count));
        Assert.Equal("ต่อ", Assert.IsType<Block.Paragraph>(blocks[2]).Spans[0].Text);
    }

    [Fact]
    public void Something_that_only_looks_like_a_table_stays_text()
    {
        // No rule line under the header, or a rule with a different number of cells: plain text, as before.
        Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("a | b\nc | d")));
        Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("a | b\n---|---|---\nc | d")));
        // A table inside a code fence is code.
        var fenced = MessageFormat.Blocks("```\n| a |\n|---|\n```");
        Assert.IsType<Block.Code>(Assert.Single(fenced));
    }

    [Fact]
    public void Headings_and_lists_are_blocks()
    {
        var blocks = MessageFormat.Blocks("### หัวข้อ C#\n- **ก** — หนึ่ง\n- ข\n3. สาม\n4. สี่\n*ยิ้ม* จบ");
        var heading = Assert.IsType<Block.Heading>(blocks[0]);
        Assert.Equal(3, heading.Level);
        Assert.Equal("หัวข้อ C#", heading.Spans[0].Text);
        var bullets = Assert.IsType<Block.Bullets>(blocks[1]);
        Assert.False(bullets.Ordered);
        Assert.Equal(2, bullets.Items.Count);
        Assert.Contains(bullets.Items[0], span => span is Span.Bold { Value: "ก" });
        var numbered = Assert.IsType<Block.Bullets>(blocks[2]);
        Assert.True(numbered.Ordered);
        Assert.Equal(3, numbered.Start);
        Assert.Equal(2, numbered.Items.Count);
        // *ยิ้ม* is an action, not a bullet.
        var last = Assert.IsType<Block.Paragraph>(blocks[3]);
        Assert.Contains(last.Spans, span => span is Span.Action { Value: "ยิ้ม" });
    }

    [Fact]
    public void Highlight_marks_a_phrase_but_not_a_comparison()
    {
        var spans = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("แนะนำ ==Tamiya เป็นตัวหลัก== ครับ"))).Spans;
        Assert.Contains(spans, span => span is Span.Highlight { Value: "Tamiya เป็นตัวหลัก" });
        var plain = Assert.IsType<Block.Paragraph>(Assert.Single(MessageFormat.Blocks("ถ้า a == b และ c == d"))).Spans;
        Assert.DoesNotContain(plain, span => span is Span.Highlight);
        Assert.Equal("แนะนำ Tamiya ครับ", MessageFormat.Preview("แนะนำ ==Tamiya== ครับ"));
    }
}

public class AddressAndConfigTests
{
    [Theory]
    [InlineData("mimi.example.com", "https://mimi.example.com")]
    [InlineData("https://mimi.example.com/some/page?x=1", "https://mimi.example.com")]
    [InlineData("http://localhost:8787", "http://localhost:8787")]
    [InlineData("http://127.0.0.1:8787/", "http://127.0.0.1:8787")]
    [InlineData("localhost:8787", "http://localhost:8787")]
    [InlineData("127.0.0.1", "http://127.0.0.1")]
    public void Server_addresses_become_an_origin(string input, string expected) => Assert.Equal(expected, ServerAddress.Normalize(input));

    [Theory]
    [InlineData("http://mimi.example.com")]
    [InlineData("http://192.168.0.5:8787")]
    [InlineData("https://user:pass@mimi.example.com")]
    [InlineData("")]
    public void Unsafe_or_empty_addresses_are_refused(string input) => Assert.Throws<FormatException>(() => ServerAddress.Normalize(input));

    [Fact]
    public void The_socket_url_follows_the_scheme()
    {
        Assert.Equal("wss://mimi.example.com/ws", ServerAddress.WebSocketUrl("https://mimi.example.com").ToString());
        Assert.Equal("ws://localhost:8787/ws", ServerAddress.WebSocketUrl("http://localhost:8787").ToString());
    }

    [Fact]
    public void Folders_must_be_inside_home_and_not_system_ones()
    {
        var home = @"C:\Users\someone";
        Assert.Null(AppConfig.FolderProblem(@"C:\Users\someone\Mimi-Workspace", home));
        Assert.NotNull(AppConfig.FolderProblem(home, home));
        Assert.NotNull(AppConfig.FolderProblem(@"C:\Windows", home));
        Assert.NotNull(AppConfig.FolderProblem(@"C:\Users\someone\AppData\Roaming", home));
        Assert.NotNull(AppConfig.FolderProblem(@"relative\dir", home));
    }

    [Fact]
    public void The_Electron_config_is_read_and_its_unknown_fields_survive_a_write()
    {
        var dir = Directory.CreateTempSubdirectory("mimi-config-");
        try
        {
            var home = dir.FullName;
            var file = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new
            {
                server = "https://mimi.example.com/",
                autoLockMinutes = 15,
                pcAgent = new { enabled = false, autoOn = 1, shell = true, folders = new[] { Path.Combine(home, "Work"), @"C:\Windows" }, apps = new[] { " notepad " } },
                window = new { bounds = new { x = 10, y = 20, width = 410, height = 820 }, maximized = false, hideOnBlur = true, onTop = false },
                somethingNew = "kept",
            }));
            var config = AppConfig.Read(file, home);
            Assert.Equal("https://mimi.example.com", config.Server);
            Assert.Equal(15, config.AutoLockMinutes);
            Assert.False(config.PcAgent.Enabled);
            Assert.True(config.PcAgent.Shell);
            Assert.Equal([Path.Combine(home, "Work")], config.PcAgent.Folders);
            Assert.Equal(["notepad"], config.PcAgent.Apps);
            Assert.Equal(new WindowBounds(10, 20, 410, 820), config.Window.Bounds);
            Assert.True(config.Window.HideOnBlur);

            config.TextSize = 2;
            config.LastNotificationId = 41;
            config.Write(file);
            var json = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
            Assert.Equal("kept", json.GetProperty("somethingNew").GetString());
            Assert.False(json.GetProperty("pcAgent").GetProperty("enabled").GetBoolean());
            Assert.Equal(1, json.GetProperty("pcAgent").GetProperty("autoOn").GetInt32());
            var again = AppConfig.Read(file, home);
            Assert.Equal(2, again.TextSize);
            Assert.Equal(41, again.LastNotificationId);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_config_from_before_the_default_flipped_turns_the_pc_agent_on_once()
    {
        var dir = Directory.CreateTempSubdirectory("mimi-config-");
        try
        {
            var file = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(file, """{"server":"","pcAgent":{"enabled":false}}""");
            Assert.True(AppConfig.Read(file, dir.FullName).PcAgent.Enabled);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_session_is_sealed_and_only_given_back_for_its_server()
    {
        var dir = Directory.CreateTempSubdirectory("mimi-vault-");
        try
        {
            var vault = new SessionVault(Path.Combine(dir.FullName, "session.dpapi"));
            vault.Store(new SavedSession("https://a.example", "secret-token-123", "tester", true));
            Assert.DoesNotContain("secret-token-123", Encoding.UTF8.GetString(File.ReadAllBytes(vault.File)));
            Assert.Equal("secret-token-123", vault.Load("https://a.example")?.Token);
            Assert.Null(vault.Load("https://b.example"));
            // "Not my device": nothing is written.
            vault.Store(new SavedSession("https://a.example", "t2", "", Remember: false));
            Assert.False(File.Exists(vault.File));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_agents_browser_profile_does_not_reveal_the_account()
    {
        var folders = AppFolders.For(@"C:\Users\x\AppData\Roaming", @"C:\Users\x\AppData\Local");
        var dir = folders.AgentBrowserDir("https://mimi.example.com", "tester");
        Assert.StartsWith(@"C:\Users\x\AppData\Local\Mimi\agent-browser\", dir);
        Assert.DoesNotContain("tester", dir);
        Assert.Equal(dir, folders.AgentBrowserDir("https://mimi.example.com", "tester"));
    }
}

public class UpdaterTests
{
    [Theory]
    [InlineData("v1.2.10", "1.2.9", true)]
    [InlineData("0.9.0", "0.8.1-prototype", true)]
    [InlineData("0.8.1", "0.8.1-prototype", false)]
    [InlineData("0.8.0", "0.8.1", false)]
    public void Versions_compare_like_the_Electron_updater(string candidate, string current, bool newer) => Assert.Equal(newer, Updater.IsNewer(candidate, current));

    private static JsonElement Release(bool prerelease = false) => JsonDocument.Parse(JsonSerializer.Serialize(new
    {
        tag_name = "v0.9.0",
        draft = false,
        prerelease,
        html_url = "https://github.com/x/y/releases/v0.9.0",
        assets = new object[]
        {
            new { name = "Mimi-0.9.0-win-x64.zip", browser_download_url = "https://dl/x64.zip", size = 1234 },
            new { name = "Mimi-0.9.0-win-arm64.zip", browser_download_url = "https://dl/arm64.zip", size = 1200 },
            new { name = "SHA256SUMS.txt", browser_download_url = "https://dl/sums", size = 100 },
        },
    })).RootElement;

    [Fact]
    public void A_newer_release_with_a_build_for_this_computer_is_offered()
    {
        var update = Updater.FromRelease(Release(), "0.8.1-prototype", "arm64")!;
        Assert.Equal("0.9.0", update.Version);
        Assert.Equal("https://dl/arm64.zip", update.Url);
        Assert.Equal("https://dl/sums", update.SumsUrl);
        Assert.Null(Updater.FromRelease(Release(prerelease: true), "0.8.1", "x64"));
        Assert.Null(Updater.FromRelease(Release(), "0.9.0", "x64"));
    }

    [Fact]
    public void The_download_must_match_the_published_checksum()
    {
        var zip = Path.GetTempFileName();
        try
        {
            File.WriteAllText(zip, "the app");
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("the app")));
            var update = new UpdateInfo("0.9.0", "u", "Mimi-0.9.0-win-x64.zip", 7, null, "s");
            Updater.CheckDownload(zip, update, $"{hash}  Mimi-0.9.0-win-x64.zip\n");
            Assert.Throws<InvalidDataException>(() => Updater.CheckDownload(zip, update, $"{new string('0', 64)} *Mimi-0.9.0-win-x64.zip\n"));
            Assert.Throws<InvalidDataException>(() => Updater.CheckDownload(zip, update, "nothing here"));
            Assert.Throws<InvalidDataException>(() => Updater.CheckDownload(zip, update with { Size = 8 }, $"{hash}  Mimi-0.9.0-win-x64.zip"));
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public void A_signed_app_takes_only_an_update_from_the_same_publisher()
    {
        (bool, string?) Signed(string file) => file == "next-bad" ? (true, "CN=Someone Else") : file == "unsigned" ? (false, null) : (true, "CN=Mimi");
        Updater.CheckSignature("current", "next", Signed);
        Assert.Throws<InvalidDataException>(() => Updater.CheckSignature("current", "next-bad", Signed));
        Assert.Throws<InvalidDataException>(() => Updater.CheckSignature("current", "unsigned", Signed));
        Updater.CheckSignature("unsigned", "anything", Signed); // nothing to compare against
    }

    [Fact]
    public void The_swap_script_waits_mirrors_and_restarts()
    {
        var script = Updater.SwapScript(42, mirror: true);
        Assert.Contains("PID eq 42", script);
        Assert.Contains("robocopy \"%MIMI_UPDATE_SOURCE%\" \"%MIMI_UPDATE_TARGET%\" /MIR /XF \"Uninstall Mimi.exe\"", script);
        Assert.Contains("start \"\" \"%MIMI_UPDATE_TARGET%\\Mimi.exe\"", script);
        Assert.DoesNotContain("/MIR", Updater.SwapScript(42, mirror: false));
        Assert.True(script.All(char.IsAscii)); // nothing in the file depends on the console's code page
    }

    [Fact]
    public void Only_the_installers_own_folder_is_mirrored()
    {
        const string local = @"C:\Users\x\AppData\Local";
        Assert.True(Updater.OwnsFolder(@"C:\Users\x\AppData\Local\Programs\Mimi\", local));
        Assert.True(Updater.OwnsFolder(@"c:\users\x\appdata\local\programs\mimi", local));
        Assert.False(Updater.OwnsFolder(@"D:\Tools", local));
        Assert.False(Updater.OwnsFolder(@"C:\Users\x\Downloads\Mimi", local));
        Assert.False(Updater.OwnsFolder(@"C:\Users\x\AppData\Local\Programs", local));
    }

    /// <summary>The script itself, run by cmd, in folders named as a Thai account's would be (and with %, &amp;, spaces).</summary>
    [Theory]
    [InlineData("somchai", true)]
    [InlineData("สมชาย ใจดี", true)]
    [InlineData("100% a&b ^ (x)", false)]
    public void The_swap_script_copies_in_folders_with_any_name(string user, bool mirror)
    {
        var root = Path.Combine(Path.GetTempPath(), "mimi-swap-" + Guid.NewGuid().ToString("n"));
        try
        {
            var stage = Path.Combine(root, user, "stage");
            var source = Path.Combine(stage, "new", "Mimi");
            var target = Path.Combine(root, user, "Programs", "Mimi");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, "version.txt"), "new");
            File.WriteAllText(Path.Combine(target, "version.txt"), "old-version");
            File.WriteAllText(Path.Combine(target, "the persons own file.txt"), "mine");
            // Without the line that would start the app; a process id that is not running.
            var script = string.Join("\r\n", Updater.SwapScript(999999, mirror).Split("\r\n").Where(line => !line.StartsWith("start ", StringComparison.Ordinal)));
            var file = Path.Combine(stage, "update.cmd");
            File.WriteAllText(file, script);
            using var process = System.Diagnostics.Process.Start(Updater.SwapProcess(file, source, target, stage))!;
            Assert.True(process.WaitForExit(60_000));
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "version.txt")));
            Assert.Equal(!mirror, File.Exists(Path.Combine(target, "the persons own file.txt")));
            Assert.False(Directory.Exists(stage));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}

public class PcAgentTests
{
    [Fact]
    public void Consent_lines_and_status_lines_are_read()
    {
        var request = PcAgentHost.ParseConsent("""@@mimi-consent@@{"id":"c1","tool":"write_file","risk":"write","summary":"เขียนไฟล์ a.txt"}""");
        Assert.Equal(new ConsentRequest("c1", "write_file", "write", "เขียนไฟล์ a.txt"), request);
        Assert.Null(PcAgentHost.ParseConsent("@@mimi-consent@@{broken"));
        Assert.Null(PcAgentHost.ParseConsent("hello"));
        Assert.Equal("เชื่อมต่อแล้ว", PcAgentHost.StatusOf("[pc-agent] connected to ws://localhost:8787/ws"));
        Assert.Equal("หลุด กำลังต่อใหม่…", PcAgentHost.StatusOf("[pc-agent] disconnected (1006); retrying"));
        Assert.Equal("เซิร์ฟเวอร์ไม่รับ", PcAgentHost.StatusOf("core rejected the token"));
        Assert.Null(PcAgentHost.StatusOf("tool ran"));
    }

    [Fact]
    public void The_job_question_and_the_list_of_allowed_jobs_are_read()
    {
        var request = PcAgentHost.ParseConsent("""@@mimi-consent@@{"id":"c2","tool":"job_open","risk":"shell","summary":"s","job":{"title":"Animatic","folder":"C:\\Work\\animatic","minutes":240}}""");
        Assert.Equal(new ConsentJob("Animatic", @"C:\Work\animatic", 240), request!.Job);
        var jobs = PcAgentHost.ParseJobs("""@@mimi-jobs@@[{"jobId":"j1","title":"Animatic","folder":"C:\\Work\\animatic","expiresAt":"2026-12-07T10:00:00.000Z"},{"title":"no id"}]""");
        Assert.Equal([new PcJob("j1", "Animatic", @"C:\Work\animatic", "2026-12-07T10:00:00.000Z")], jobs);
        Assert.Empty(PcAgentHost.ParseJobs("@@mimi-jobs@@[]")!);
        Assert.Null(PcAgentHost.ParseJobs("@@mimi-jobs@@{broken"));
        Assert.Null(PcAgentHost.ParseJobs("@@mimi-consent@@{}"));
    }

    [Fact]
    public void The_agent_gets_no_token_in_its_environment()
    {
        var env = PcAgentHost.AgentEnvironment("ws://localhost:8787/ws", [@"C:\Users\x\Work"], [], shell: false, @"C:\cache\agent-browser\1",
            new Dictionary<string, string?> { ["PATH"] = @"C:\Windows", ["USERPROFILE"] = @"C:\Users\x", ["MIMI_TOKEN"] = "leak", ["SECRET_KEY"] = "leak" });
        Assert.Equal("1", env["MIMI_TOKEN_STDIN"]);
        Assert.Equal("0", env["MIMI_PC_SHELL"]);
        Assert.Equal(@"C:\Users\x", env["HOME"]);
        Assert.DoesNotContain(env.Values, value => value == "leak");
        Assert.False(env.ContainsKey("MIMI_BROWSER_PATH"));
    }
}

/// <summary>An HTTP server in the test for the range stream and the API client.</summary>
public sealed class LocalServer : IDisposable
{
    private HttpListener listener = new();
    public string Url { get; } = "";
    public List<string> Ranges { get; } = [];
    public Func<HttpListenerContext, Task>? Handle { get; set; }

    public LocalServer()
    {
        // A free port: a random one, again when another test (or program) holds it.
        for (var attempt = 0; ; attempt++)
        {
            Url = $"http://127.0.0.1:{Random.Shared.Next(20000, 60000)}";
            listener = new HttpListener();
            listener.Prefixes.Add(Url + "/");
            try
            {
                listener.Start();
                break;
            }
            catch (HttpListenerException) when (attempt < 20)
            {
                listener.Close();
            }
        }
        _ = Loop();
    }

    private async Task Loop()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }
            Ranges.Add(context.Request.Headers["Range"] ?? "");
            try
            {
                if (Handle is not null) await Handle(context);
            }
            finally
            {
                context.Response.Close();
            }
        }
    }

    public void Dispose() => listener.Close();
}

public class HttpTests
{
    private static async Task ServeRange(HttpListenerContext context, byte[] body, bool honour = true)
    {
        Assert.Equal("Bearer tok", context.Request.Headers["Authorization"]);
        var range = context.Request.Headers["Range"];
        if (!honour || range is null)
        {
            context.Response.StatusCode = 200;
            await context.Response.OutputStream.WriteAsync(body);
            return;
        }
        var parts = range["bytes=".Length..].Split('-');
        var from = long.Parse(parts[0]);
        var to = parts[1].Length > 0 ? Math.Min(long.Parse(parts[1]), body.Length - 1) : body.Length - 1;
        if (from >= body.Length)
        {
            context.Response.StatusCode = 416;
            return;
        }
        context.Response.StatusCode = 206;
        context.Response.Headers["Content-Range"] = $"bytes {from}-{to}/{body.Length}";
        context.Response.ContentType = "audio/wav";
        await context.Response.OutputStream.WriteAsync(body.AsMemory((int)from, (int)(to - from + 1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_range_stream_reads_and_seeks_with_the_token(bool honour)
    {
        var body = Enumerable.Range(0, 700_000).Select(i => (byte)(i % 251)).ToArray();
        using var server = new LocalServer { Handle = context => ServeRange(context, body, honour) };
        using var http = new HttpClient();
        var api = new MimiApi(http, () => server.Url, () => "tok");
        await using var stream = await HttpRangeStream.Open(http, (from, to) => api.RangeRequest(api.Absolute("/api/files/12"), from, to));
        Assert.Equal(body.Length, stream.Length);
        var buffer = new byte[1000];
        stream.Seek(600_000, SeekOrigin.Begin);
        Assert.Equal(1000, stream.Read(buffer));
        Assert.Equal(body.AsSpan(600_000, 1000).ToArray(), buffer);
        stream.Position = 10;
        var all = new MemoryStream();
        await stream.CopyToAsync(all);
        Assert.Equal(body.Length - 10, all.Length);
        if (honour) Assert.All(server.Ranges, range => Assert.StartsWith("bytes=", range));
        else Assert.Single(server.Ranges); // read once, kept
    }

    [Fact]
    public async Task Errors_of_the_api_carry_the_servers_message_and_two_factor()
    {
        using var server = new LocalServer
        {
            Handle = async context =>
            {
                context.Response.StatusCode = 401;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"error":"Enter the code from your authenticator app.","twoFactor":true}"""));
            },
        };
        using var http = new HttpClient();
        var api = new MimiApi(http, () => server.Url, () => null);
        var error = await Assert.ThrowsAsync<MimiHttpException>(() => api.Login(new LoginRequest("tester", "password123")));
        Assert.True(error.TwoFactor);
        Assert.Equal(HttpStatusCode.Unauthorized, error.Status);
        Assert.Equal("Enter the code from your authenticator app.", error.Message);
    }
}

/// <summary>The Workspace window's three zones (sessions | chat | dock): widths, closing, narrow windows, config.</summary>
public class WorkspaceLayoutTests
{
    private const double Wide = 1380;

    [Fact]
    public void All_three_zones_open_use_the_default_widths_and_the_chat_gets_the_rest()
    {
        var zones = WorkspaceLayout.Compute(new WorkspaceLayoutState(), Wide);
        Assert.True(zones.LeftShown && zones.RightShown);
        Assert.Equal((260d, 420d), (zones.Left, zones.Right));
        Assert.Equal(Wide - 260 - 420 - 2 * WorkspaceLayout.Splitter, zones.Center, 6);
        Assert.Equal(Wide, zones.Left + zones.Center + zones.Right + zones.LeftSplitter + zones.RightSplitter, 6);
        Assert.Equal(DockTabs.Files, new WorkspaceLayoutState().DockTab);
    }

    [Fact]
    public void Closing_one_zone_leaves_no_gap_and_closing_both_gives_the_chat_everything()
    {
        var state = new WorkspaceLayoutState { LeftVisible = false };
        var noLeft = WorkspaceLayout.Compute(state, Wide);
        Assert.Equal((false, 0d, 0d), (noLeft.LeftShown, noLeft.Left, noLeft.LeftSplitter));
        Assert.Equal(Wide - 420 - WorkspaceLayout.Splitter, noLeft.Center, 6);

        state = new WorkspaceLayoutState { RightVisible = false };
        var noRight = WorkspaceLayout.Compute(state, Wide);
        Assert.Equal((false, 0d), (noRight.RightShown, noRight.Right));
        Assert.Equal(Wide - 260 - WorkspaceLayout.Splitter, noRight.Center, 6);

        state = new WorkspaceLayoutState { LeftVisible = false, RightVisible = false };
        var alone = WorkspaceLayout.Compute(state, Wide);
        Assert.Equal((Wide, 0d, 0d), (alone.Center, alone.Left, alone.Right));
        Assert.Equal(0, alone.LeftSplitter + alone.RightSplitter);
    }

    [Fact]
    public void A_saved_fraction_follows_the_window_and_never_goes_under_the_minimum()
    {
        var state = new WorkspaceLayoutState { LeftRatio = 0.25, RightRatio = 0.3 };
        var zones = WorkspaceLayout.Compute(state, 2000);
        Assert.Equal((500d, 600d), (zones.Left, zones.Right));
        // The same fractions on a smaller window: the minimum widths hold.
        var small = WorkspaceLayout.Compute(new WorkspaceLayoutState { LeftRatio = 0.05, RightRatio = 0.05 }, 1200);
        Assert.Equal((WorkspaceLayout.MinLeft, WorkspaceLayout.MinRight), (small.Left, small.Right));
    }

    [Fact]
    public void A_window_narrower_than_the_minimums_shrinks_first_then_hides_the_zone_opened_last()
    {
        var state = new WorkspaceLayoutState();
        // Minimums 180 + 320 + 420 + 2 splitters = 930: at 1000 both fit, shrunk toward their minimums.
        var squeezed = WorkspaceLayout.Compute(state, 1000);
        Assert.True(squeezed.LeftShown && squeezed.RightShown);
        Assert.Equal(WorkspaceLayout.MinCenter, squeezed.Center, 6);
        Assert.InRange(squeezed.Left, WorkspaceLayout.MinLeft, WorkspaceLayout.DefaultLeft);
        Assert.InRange(squeezed.Right, WorkspaceLayout.MinRight, WorkspaceLayout.DefaultRight);
        Assert.Equal(1000, squeezed.Left + squeezed.Center + squeezed.Right + squeezed.LeftSplitter + squeezed.RightSplitter, 6);

        // Under 930 the zone opened last gives way, and the saved state is untouched.
        var narrow = WorkspaceLayout.Compute(state, 900, lastOpened: WorkspaceSide.Right);
        Assert.Equal((true, false, true), (narrow.LeftShown, narrow.RightShown, narrow.RightSqueezed));
        Assert.True(state.RightVisible);
        var other = WorkspaceLayout.Compute(state, 900, lastOpened: WorkspaceSide.Left);
        Assert.Equal((false, true, true), (other.LeftShown, other.RightShown, other.LeftSqueezed));

        // Narrower than the chat alone: nothing else shows and the chat is the whole window.
        var tiny = WorkspaceLayout.Compute(state, 300);
        Assert.Equal((false, false, 300d), (tiny.LeftShown, tiny.RightShown, tiny.Center));
        Assert.True(tiny.LeftSqueezed && tiny.RightSqueezed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_window_width_that_makes_no_sense_never_throws_or_goes_negative(double width)
    {
        var zones = WorkspaceLayout.Compute(new WorkspaceLayoutState(), width);
        Assert.True(zones.Center >= 0 && zones.Left >= 0 && zones.Right >= 0);
    }

    [Fact]
    public void Dragging_keeps_a_zone_inside_its_minimum_and_what_the_chat_needs()
    {
        var state = new WorkspaceLayoutState();
        Assert.Equal(WorkspaceLayout.MinLeft, WorkspaceLayout.Resize(state, WorkspaceSide.Left, 10, Wide));
        // The far end: 1380 - 2 splitters - chat minimum - the dock's 420.
        var most = WorkspaceLayout.Resize(state, WorkspaceSide.Left, 5000, Wide);
        Assert.Equal(Wide - 2 * WorkspaceLayout.Splitter - WorkspaceLayout.MinCenter - 420, most, 6);
        Assert.Equal(WorkspaceLayout.MinCenter, WorkspaceLayout.Compute(state, Wide).Center, 4);

        var right = WorkspaceLayout.Resize(state, WorkspaceSide.Right, 5000, Wide);
        Assert.True(right >= WorkspaceLayout.MinRight);
        Assert.True(WorkspaceLayout.Compute(state, Wide).Center >= WorkspaceLayout.MinCenter - 0.001);

        // A zone that is closed cannot be resized.
        var closed = new WorkspaceLayoutState { RightVisible = false };
        Assert.Equal(0, WorkspaceLayout.Resize(closed, WorkspaceSide.Right, 500, Wide));
        Assert.Null(closed.RightRatio);
        // A pixel value that is not a number changes nothing.
        var keep = new WorkspaceLayoutState();
        Assert.Equal(420, WorkspaceLayout.Resize(keep, WorkspaceSide.Right, double.NaN, Wide));
        Assert.Null(keep.RightRatio);
    }

    [Fact]
    public void A_keyboard_step_and_a_reset_move_a_zone_and_bring_it_back()
    {
        var state = new WorkspaceLayoutState();
        var before = WorkspaceLayout.Compute(state, Wide).Right;
        WorkspaceLayout.Resize(state, WorkspaceSide.Right, before + WorkspaceLayout.KeyStep, Wide);
        Assert.Equal(before + WorkspaceLayout.KeyStep, WorkspaceLayout.Compute(state, Wide).Right, 0);
        WorkspaceLayout.Reset(state, WorkspaceSide.Right);
        Assert.Null(state.RightRatio);
        Assert.Equal(before, WorkspaceLayout.Compute(state, Wide).Right, 6);
    }

    [Fact]
    public void The_layout_survives_a_round_trip_through_the_config_file()
    {
        var file = Path.Combine(Path.GetTempPath(), $"mimi-layout-{Guid.NewGuid():n}.json");
        try
        {
            var config = AppConfig.Defaults(Path.GetTempPath());
            config.WorkspaceLayout = new WorkspaceLayoutState { LeftVisible = false, RightVisible = true, RightRatio = 0.31, DockTab = DockTabs.Terminal };
            config.Write(file);
            var read = AppConfig.Read(file, Path.GetTempPath()).WorkspaceLayout;
            Assert.Equal((false, true, null, 0.31, DockTabs.Terminal), (read.LeftVisible, read.RightVisible, read.LeftRatio, read.RightRatio, read.DockTab));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("""{"windows":{"theme":"dark"}}""")]                                                    // nothing saved yet
    [InlineData("""{"windows":{"workspaceLayout":7}}""")]                                               // not an object
    [InlineData("""{"windows":{"workspaceLayout":{"leftVisible":"yes","rightRatio":"wide","dockTab":9}}}""")] // wrong kinds
    [InlineData("""{"windows":{"workspaceLayout":{"leftRatio":-1,"rightRatio":0,"dockTab":"nope"}}}""")]  // out of range
    [InlineData("""{"windows":{"workspaceLayout":{"leftRatio":5,"rightRatio":1e999}}}""")]               // far too big
    public void A_damaged_or_missing_layout_in_the_config_means_the_defaults_and_never_a_crash(string json)
    {
        var file = Path.Combine(Path.GetTempPath(), $"mimi-layout-{Guid.NewGuid():n}.json");
        File.WriteAllText(file, json);
        try
        {
            var layout = AppConfig.Read(file, Path.GetTempPath()).WorkspaceLayout;
            Assert.Equal((true, true, null, null, DockTabs.Files), (layout.LeftVisible, layout.RightVisible, layout.LeftRatio, layout.RightRatio, layout.DockTab));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Ratios_that_are_too_small_are_clamped_and_two_that_leave_no_room_start_over()
    {
        var clamped = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"leftRatio":0.001,"rightRatio":0.9}"""));
        // 0.05 + 0.6 stays under the limit and keeps both, each clamped into [0.05, 0.6].
        Assert.Equal((WorkspaceLayout.MinRatio, WorkspaceLayout.MaxRatio), (clamped.LeftRatio, clamped.RightRatio));

        var tooWide = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"leftRatio":0.5,"rightRatio":0.5}"""));
        Assert.Equal((null, null), (tooWide.LeftRatio, tooWide.RightRatio));
        // Ratios that do not add up to anything in particular (0.2 + 0.3 of the window) are fine as they are.
        var odd = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"leftRatio":0.2,"rightRatio":0.3}"""));
        Assert.Equal((0.2, 0.3), (odd.LeftRatio, odd.RightRatio));
    }

    [Fact]
    public void An_unknown_dock_tab_is_the_files_tab_and_every_known_one_is_kept()
    {
        Assert.Equal(DockTabs.Files, DockTabs.Normalize(null));
        Assert.Equal(DockTabs.Files, DockTabs.Normalize("sessions"));
        Assert.All(DockTabs.All, id => Assert.Equal(id, DockTabs.Normalize(id)));
        Assert.Equal(9, DockTabs.All.Count);
    }

    [Fact]
    public void The_dock_starts_with_browser_files_and_terminal_open_on_files()
    {
        var state = new WorkspaceLayoutState();
        Assert.Equal([DockTabs.Browser, DockTabs.Files, DockTabs.Terminal], state.OpenTabs);
        Assert.Equal(DockTabs.Files, state.DockTab);
    }

    [Fact]
    public void Opening_a_closed_tab_adds_it_at_the_end_and_chooses_it_and_an_open_one_is_only_chosen()
    {
        var state = new WorkspaceLayoutState();
        state.OpenTab(DockTabs.Changes);
        Assert.Equal([DockTabs.Browser, DockTabs.Files, DockTabs.Terminal, DockTabs.Changes], state.OpenTabs);
        Assert.Equal(DockTabs.Changes, state.DockTab);
        state.OpenTab(DockTabs.Browser);
        Assert.Equal(4, state.OpenTabs.Count);
        Assert.Equal(DockTabs.Browser, state.DockTab);
        state.OpenTab("nonsense");
        Assert.Equal(DockTabs.Files, state.DockTab);
    }

    [Fact]
    public void Closing_the_chosen_tab_chooses_its_neighbour_and_the_last_tab_cannot_be_closed()
    {
        var state = new WorkspaceLayoutState();
        state.OpenTab(DockTabs.Files);
        Assert.True(state.CloseTab(DockTabs.Files));
        Assert.Equal((DockTabs.Terminal, 2), (state.DockTab, state.OpenTabs.Count)); // the next one
        Assert.True(state.CloseTab(DockTabs.Terminal));
        Assert.Equal(DockTabs.Browser, state.DockTab); // none after it: the one before
        Assert.False(state.CloseTab(DockTabs.Browser)); // the last stays
        Assert.False(state.CloseTab(DockTabs.Plan)); // not open
        // Closing a tab that is not the chosen one leaves the choice alone.
        var other = new WorkspaceLayoutState();
        Assert.True(other.CloseTab(DockTabs.Browser));
        Assert.Equal(DockTabs.Files, other.DockTab);
    }

    [Fact]
    public void The_open_tabs_survive_a_round_trip_and_a_damaged_list_is_cleaned_up()
    {
        var state = new WorkspaceLayoutState();
        state.OpenTab(DockTabs.Plan);
        state.CloseTab(DockTabs.Browser);
        var back = WorkspaceLayoutState.FromJson(state.ToJson());
        Assert.Equal(state.OpenTabs, back.OpenTabs);
        Assert.Equal(state.DockTab, back.DockTab);

        // unknown ids and repeats go, a list with nothing usable means the defaults, a choice outside the list joins it
        var cleaned = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTab":"plan","dockTabs":["files","x",7,"files","terminal"]}"""));
        Assert.Equal([DockTabs.Files, DockTabs.Terminal, DockTabs.Plan], cleaned.OpenTabs);
        Assert.Equal(DockTabs.Plan, cleaned.DockTab);
        var none = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTabs":["x",3]}"""));
        Assert.Equal(DockTabs.DefaultOpen, none.OpenTabs);
        var notAList = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTabs":"files"}"""));
        Assert.Equal(DockTabs.DefaultOpen, notAList.OpenTabs);
        // a config from before the strip existed keeps its chosen tab, wherever it was
        var old = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTab":"changes"}"""));
        Assert.Contains(DockTabs.Changes, old.OpenTabs);
        Assert.Equal(DockTabs.Changes, old.DockTab);
        // a chosen tab with a strip that does not name one: the strip decides
        var only = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTabs":["terminal"]}"""));
        Assert.Equal((DockTabs.Terminal, 1), (only.DockTab, only.OpenTabs.Count));
    }
}

public class WorkspaceChatTests
{
    [Fact]
    public void Extensions_switched_off_are_remembered_and_everything_new_starts_on()
    {
        var off = new List<string>();
        Assert.True(ExtensionChoice.IsOn(off, ExtensionChoice.Mcp("browse")));
        Assert.False(ExtensionChoice.Toggle(off, ExtensionChoice.Mcp("browse")));
        Assert.False(ExtensionChoice.IsOn(off, "MCP:Browse"), "a key is compared ignoring case");
        Assert.True(ExtensionChoice.IsOn(off, ExtensionChoice.Skill("browse")), "a skill is not the MCP server of the same name");
        Assert.True(ExtensionChoice.Toggle(off, ExtensionChoice.Mcp("browse")));
        Assert.Empty(off);
        Assert.True(ExtensionChoice.Toggle(off, " "), "an empty key changes nothing");
        Assert.Empty(off);

        var state = new WorkspaceLayoutState();
        ExtensionChoice.Toggle(state.OffExtensions, ExtensionChoice.Skill("review"));
        var back = WorkspaceLayoutState.FromJson(state.ToJson());
        Assert.Equal(["skill:review"], back.OffExtensions);
        // A damaged value reads as "nothing switched off"; an old config without the key too.
        Assert.Empty(WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"offExtensions":"x"}""")).OffExtensions);
        Assert.Empty(WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"leftVisible":true}""")).OffExtensions);
    }

    [Fact]
    public void Chat_settings_round_trip_and_damaged_values_fall_back()
    {
        var state = new WorkspaceLayoutState { ChatMode = ChatModes.Plan, ChatModel = "opencode/glm-5.3", ChatEffort = ChatEfforts.High };
        RecentList.Touch(state.RecentModels, "opencode/glm-5.3", RecentList.MaxModels);
        RecentList.Touch(state.RecentFolders, @"C:\work\sample-app", RecentList.MaxFolders);
        var back = WorkspaceLayoutState.FromJson(state.ToJson());
        Assert.Equal((ChatModes.Plan, "opencode/glm-5.3", ChatEfforts.High), (back.ChatMode, back.ChatModel, back.ChatEffort));
        Assert.Equal(state.RecentModels, back.RecentModels);
        Assert.Equal(state.RecentFolders, back.RecentFolders);

        var bad = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"chatMode":"god","chatEffort":7,"chatModel":3,"recentModels":"x","recentFolders":["a","A",3,"","b"]}"""));
        Assert.Equal((ChatModes.Default, ChatEfforts.Default, ""), (bad.ChatMode, bad.ChatEffort, bad.ChatModel));
        Assert.Empty(bad.RecentModels);
        Assert.Equal(["a", "b"], bad.RecentFolders);
        // a config from before the chat existed
        var old = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"dockTab":"files"}"""));
        Assert.Equal(ChatModes.Build, old.ChatMode);
        Assert.NotEqual(ChatModes.Bypass, ChatModes.Default);
    }

    [Fact]
    public void Recent_lists_keep_the_newest_first_without_repeats_and_within_the_cap()
    {
        var list = new List<string>();
        foreach (var item in new[] { "a", "b", "c", "A", "d", "e", "f" }) RecentList.Touch(list, item, 4);
        Assert.Equal(["f", "e", "d", "A"], list);
        RecentList.Touch(list, "  ", 4);
        Assert.Equal(4, list.Count);
    }

    [Fact]
    public void The_model_picker_groups_by_provider_puts_recent_first_and_searches_every_word()
    {
        (string Ref, string Label)[] models = [("opencode/glm-5.3", "GLM-5.3"), ("opencode/glm-5.4", "GLM-5.4"), ("anthropic/haiku", "Claude Haiku 5.5"), ("mock/mock-chat", "Mock chat")];
        var all = ModelPicker.Groups(models, "", ["opencode/glm-5.4", "gone/x"], "Recent");
        Assert.Equal(["Recent", "anthropic", "mock", "opencode"], all.Select(group => group.Heading));
        Assert.Equal(["opencode/glm-5.4"], all[0].Models.Select(model => model.Ref));
        Assert.Equal(["opencode/glm-5.3", "opencode/glm-5.4"], all[3].Models.Select(model => model.Ref));
        // a search is flat: no "Recent" copy, every word has to match the label or the ref
        var found = ModelPicker.Groups(models, "glm 5.4", ["opencode/glm-5.4"], "Recent");
        Assert.Equal([("opencode", 1)], found.Select(group => (group.Heading, group.Models.Count)));
        Assert.Empty(ModelPicker.Groups(models, "nothing here", [], "Recent"));
        Assert.Equal("", ModelPicker.Provider("plain"));
    }

    [Fact]
    public void The_grouped_picker_orders_favorites_presets_recent_then_providers_and_hides_recent_while_searching()
    {
        PickerModel M(string modelRef, string provider, string type, bool? reasoning = true, double? costIn = 1, double? costOut = 2) =>
            new(modelRef, modelRef[(provider.Length + 1)..], provider, provider, type, costIn, costOut, null, reasoning);
        var models = new[]
        {
            M("opencode-go/deepseek-v4-flash", "opencode-go", "chat"),
            M("opencode-go/glm-5.2", "opencode-go", "chat"),
            M("openai/gpt-5", "openai", "chat"),
            M("openai/text-embedding-3-small", "openai", "embedding", reasoning: false),
            M("anthropic/claude-sonnet-4.5", "anthropic", "chat", costIn: null, costOut: null),
        };
        var presets = new[] { new PickerPreset("chat-flash", "opencode-go/deepseek-v4-flash", "high") };
        var all = ModelPicker.GroupsDetailed(models, "", ["anthropic/claude-sonnet-4.5"], presets,
            ["openai/gpt-5", "opencode-go/glm-5.2", "anthropic/claude-sonnet-4.5"], [], "Favorites", "Presets", "Recent");
        Assert.Equal(["favorites", "presets", "recent", "provider", "provider", "provider"], all.Select(group => group.Kind));
        Assert.True(all[0].ShowProvider);
        Assert.Equal(["chat-flash"], all[1].Presets.Select(preset => preset.Name));
        Assert.True(all.Skip(3).All(group => !group.ShowProvider), "inside a provider group the row carries no provider name");
        Assert.Equal(["anthropic", "openai", "opencode-go"], all.Skip(3).Select(group => group.ProviderId).OrderBy(id => id, StringComparer.OrdinalIgnoreCase));

        var searched = ModelPicker.GroupsDetailed(models, "deepseek", [], presets, ["openai/gpt-5"], [], "Favorites", "Presets", "Recent");
        Assert.DoesNotContain(searched, group => group.Kind == "recent");
        Assert.Equal(["opencode-go/deepseek-v4-flash"], searched.SelectMany(group => group.Models).Select(model => model.Ref));

        var folded = ModelPicker.GroupsDetailed(models, "", [], [], [], ["openai"], "Favorites", "Presets", "Recent");
        var openai = folded.Single(group => group.ProviderId == "openai");
        Assert.True(openai.Collapsed);
        Assert.Empty(openai.Models);
        Assert.Equal(2, openai.TotalCount);
    }

    [Fact]
    public void A_model_is_offered_only_where_the_core_accepts_it_for_that_capability()
    {
        // The picker must not offer a model the core refuses at save time (MODEL_NEEDS on the
        // server): a text-only chat model is no vision/image/speech model, an embedding is
        // nothing at all — and unknown catalog facts never disqualify.
        PickerModel M(string modelRef, string type, string[]? input = null, string[]? output = null) =>
            new(modelRef, modelRef, ModelPicker.Provider(modelRef), ModelPicker.Provider(modelRef), type, 1, 2, null, true)
            { Input = input, Output = output };
        var chat = M("lab/chat", "chat", ["text"], ["text"]);
        var vision = M("lab/eyes", "chat", ["text", "image"], ["text"]);
        var painter = M("lab/painter", "image", ["text"], ["image"]);
        var embedder = M("lab/embed", "embedding", ["text"], ["text"]);
        var unknown = M("lab/mystery", "—");

        Assert.True(ModelPicker.FitsCapability(chat, "model"));
        Assert.True(ModelPicker.FitsCapability(chat, "small_model"));
        Assert.True(ModelPicker.FitsCapability(chat, "web_model"));
        Assert.False(ModelPicker.FitsCapability(chat, "vision_model"), "text-only input cannot read images");
        Assert.False(ModelPicker.FitsCapability(chat, "transcript_model"), "no audio input");
        Assert.False(ModelPicker.FitsCapability(chat, "image_model"));
        Assert.False(ModelPicker.FitsCapability(chat, "speech_model"));
        Assert.False(ModelPicker.FitsCapability(chat, "video_model"));
        Assert.True(ModelPicker.FitsCapability(vision, "vision_model"));
        Assert.True(ModelPicker.FitsCapability(painter, "image_model"));
        Assert.False(ModelPicker.FitsCapability(painter, "model"), "an image model cannot answer chat");
        Assert.False(ModelPicker.FitsCapability(embedder, "model"));
        Assert.True(ModelPicker.FitsCapability(unknown, "vision_model"), "unknown metadata is offered everywhere");
        Assert.True(ModelPicker.FitsCapability(unknown, "image_model"));
        Assert.True(ModelPicker.FitsCapability(chat, null), "no capability asks for everything");
        Assert.True(ModelPicker.FitsCapability(chat, "fallback"), "an unknown key asks for everything");
    }

    [Fact]
    public void Model_family_logos_and_brand_colours_follow_the_model_not_the_gateway()
    {
        Assert.Equal("deepseek", ProviderLogos.FamilyForModel("opencode-go/deepseek-v4-flash"));
        Assert.Equal("claude-agent", ProviderLogos.FamilyForModel("anthropic/claude-sonnet-4.5"));
        Assert.Equal("google-g", ProviderLogos.FamilyForModel("google/gemini-2.5-flash"));
        Assert.Equal("openai", ProviderLogos.FamilyForModel("openai/gpt-5"));
        Assert.Equal("openai", ProviderLogos.FamilyForModel("openai/text-embedding-3-small"));
        Assert.Equal("zai", ProviderLogos.FamilyForModel("zai/glm-5.2"));
        Assert.Equal("meta", ProviderLogos.FamilyForModel("groq/llama-3.3-70b"));
        Assert.Equal("anthropic", ProviderLogos.FamilyForModel("anthropic/some-other-model"));
        Assert.Equal("", ProviderLogos.FamilyForModel("acme/thing-1"));
        Assert.Equal("#4D6BFE", ProviderLogos.BrandColor("deepseek"));
        Assert.Equal("#D97757", ProviderLogos.BrandColor("claude-agent"));
        Assert.Equal("#4285F4", ProviderLogos.BrandColor("google-g"));
        Assert.Equal("#181818", ProviderLogos.BrandColor("anthropic"));
        Assert.Equal("google-g", ProviderLogos.ProviderLogo("google"));
        Assert.Equal(["", "none", "minimal", "low", "medium", "high", "xhigh", "max"], ChatEfforts.All);
    }

    [Fact]
    public void Layout_keeps_favorite_models_and_per_model_efforts()
    {
        var state = new WorkspaceLayoutState
        {
            FavoriteModels = ["openai/gpt-5", "opencode-go/deepseek-v4-flash"],
            ModelEfforts = new Dictionary<string, string> { ["openai/gpt-5"] = "high", ["bad/ref"] = "bogus" },
        };
        var back = WorkspaceLayoutState.FromJson(System.Text.Json.Nodes.JsonNode.Parse(state.ToJson().ToJsonString()));
        Assert.Equal(["openai/gpt-5", "opencode-go/deepseek-v4-flash"], back.FavoriteModels);
        Assert.Equal("high", back.ModelEfforts["openai/gpt-5"]);
        Assert.False(back.ModelEfforts.ContainsKey("bad/ref"), "an effort outside REASONING_EFFORTS is dropped, not kept");
    }
}

public class DevServerTests
{
    [Fact]
    public void Dev_start_and_serve_scripts_are_found_with_their_ports()
    {
        var found = DevServers.Detect("""{"scripts":{"build":"tsc","serve":"node server.js","dev":"vite --port 4000","start":"next start"}}""");
        Assert.Equal([("dev", "npm run dev", 4000), ("start", "npm start", 3000), ("serve", "npm run serve", 3000)], found.Select(item => (item.Script, item.Command, item.Port)));
        Assert.Equal(5173, DevServers.Port("vite"));
        Assert.Equal(8080, DevServers.Port("PORT=nope webpack serve"));
        Assert.Equal(9000, DevServers.Port("PORT=9000 node ."));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"scripts":"x"}""")]
    [InlineData("""{"name":"x"}""")]
    public void Anything_that_is_not_a_package_json_with_scripts_gives_nothing(string text) => Assert.Empty(DevServers.Detect(text));
}

public class GitChangesTests
{
    [Fact]
    public void Porcelain_lines_become_files_with_one_letter_states()
    {
        var files = GitChanges.Parse(" M src/a.cs\nA  docs/new file.md\n?? \"x y.txt\"\nR  old.txt -> src\\moved.txt\n D gone.txt\nshort\n");
        Assert.Equal([("M", "src/a.cs"), ("A", "docs/new file.md"), ("U", "x y.txt"), ("R", "src/moved.txt"), ("D", "gone.txt")], files.Select(file => (file.State, file.Path)));
        Assert.Empty(GitChanges.Parse(""));
    }

    [Fact]
    public void Rows_put_folders_first_then_files_each_sorted_and_indented()
    {
        var rows = GitChanges.Rows([new("M", "b.txt"), new("A", "src/z.cs"), new("M", "src/ui/a.cs"), new("D", "a.txt"), new("M", "src/b.cs")]);
        Assert.Equal([(0, "src"), (1, "ui"), (2, "a.cs"), (1, "b.cs"), (1, "z.cs"), (0, "a.txt"), (0, "b.txt")], rows.Select(row => (row.Depth, row.Name)));
        Assert.All(rows.Where(row => row.File is null), row => Assert.True(row.Name is "src" or "ui"));
    }

    [Fact]
    public void Totals_add_the_lines_and_skip_binary_files()
    {
        Assert.Equal((13, 4), GitChanges.Totals("10\t2\ta.cs\n3\t2\tb.cs\n-\t-\timage.png\n\n"));
        Assert.Equal((0, 0), GitChanges.Totals(""));
    }
}
