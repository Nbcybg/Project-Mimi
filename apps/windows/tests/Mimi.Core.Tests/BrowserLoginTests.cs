using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The sign-in card of WP5 5e: the PC opens the window, the card takes "finished" / "cancel", and the password is only ever typed in the window.</summary>
public sealed class BrowserLoginTests
{
    private static ServerFrame Frame(string json) => FrameParser.Parse(json);

    private static string Catalog(string file, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Mimi.Core", "Strings", file));
        return File.ReadAllText(full);
    }

    [Fact]
    public void The_login_frames_parse_with_their_whole_view()
    {
        var login = Frame("""{"type":"pc-login-request","request":{"id":"l1","url":"https://site.test/login","reason":"อ่านหน้าบัญชี","agent":"mimi","chatId":7,"sessionId":3,"pcName":"me@PC","askedAt":"2026-12-12T10:00:00.000Z","expiresAt":"2026-12-12T10:05:00.000Z"}}""");
        var view = Assert.IsType<ServerFrame.PcLogin>(login).Request;
        Assert.Equal(("l1", "https://site.test/login", "อ่านหน้าบัญชี", "mimi", 7L, "me@PC"), (view.Id, view.Url, view.Reason, view.Agent, view.ChatId, view.PcName));

        var done = Assert.IsType<ServerFrame.PcLoginDone>(Frame("""{"type":"pc-login-done","id":"l1","outcome":"done"}"""));
        Assert.Equal(("l1", "done"), (done.Id, done.Outcome));

        var broken = Frame("""{"type":"pc-login-request","request":"nope"}""");
        Assert.IsType<ServerFrame.Unknown>(broken);
    }

    [Fact]
    public void The_welcome_replays_the_sign_in_waits_still_open_on_the_PC()
    {
        var welcome = Assert.IsType<ServerFrame.Welcome>(Frame(
            $$"""{"type":"welcome","agents":[],"defaultAgent":"mimi","pcOnline":true,"busy":false,"pendingPermissions":[],"pcConsents":[],"pcLogins":[{"id":"l1","url":"https://site.test/login","reason":"อ่านหน้าบัญชี","agent":"mimi","askedAt":"","expiresAt":""}],"api":2,"minClientApi":1}"""));
        var login = Assert.Single(welcome.PcLogins ?? []);
        Assert.Equal(("l1", "https://site.test/login"), (login.Id, login.Url));
    }

    [Fact]
    public void A_sign_in_wait_sits_between_the_PCs_questions_and_the_chats_and_ends_with_its_button()
    {
        var board = new AttentionBoard();
        board.Apply(Frame("""{"type":"chat-event","chatId":9,"sessionId":1,"agent":"mimi","event":{"type":"permission-request","request":{"id":"p1","tool":"run_shell","agent":"mimi","summary":"คำสั่ง","chatId":9}}}"""));
        Assert.True(board.Apply(Frame("""{"type":"pc-login-request","request":{"id":"l1","url":"https://site.test/login","reason":"อ่านหน้าบัญชี","agent":"mimi","chatId":9,"pcName":"me@PC","askedAt":"","expiresAt":"2026-12-12T10:05:00.000Z"}}""")));
        var login = board.BarItems[0];
        Assert.True(login.IsLogin);
        Assert.False(login.AtPc);
        Assert.Equal(("https://site.test/login", "อ่านหน้าบัญชี", "browser_request_login", "network"), (login.Url, login.Detail, login.Tool, login.Risk));
        Assert.Equal(DateTimeOffset.Parse("2026-12-12T10:05:00Z"), login.ExpiresAt);
        Assert.Equal(["l1", "p1"], board.BarItems.Select(item => item.Id));

        Assert.True(board.Apply(Frame("""{"type":"pc-login-done","id":"l1","outcome":"done"}""")));
        Assert.Equal(["p1"], board.BarItems.Select(item => item.Id));
        Assert.False(board.Apply(Frame("""{"type":"pc-login-done","id":"l1","outcome":"cancel"}""")), "a late press changes nothing");

        // A reconnect replays what is still open; the PC going away clears the wait too.
        Assert.True(board.Apply(Frame("""{"type":"pc-login-request","request":{"id":"l2","url":"https://site.test/login","reason":"","agent":"mimi","askedAt":"","expiresAt":""}}""")));
        Assert.True(board.Apply(Frame("""{"type":"pc-status","online":false}""")));
        Assert.Equal(["p1"], board.BarItems.Select(item => item.Id));
    }

    [Fact]
    public void The_cards_buttons_send_the_frame_verbatim()
    {
        Assert.Equal("""{"type":"pc-login-done","id":"l1","outcome":"done"}""", ClientFrames.PcLoginDone("l1", "done"));
        Assert.Equal("""{"type":"pc-login-done","id":"l2","outcome":"cancel"}""", ClientFrames.PcLoginDone("l2", "cancel"));
    }

    [Fact]
    public void The_cards_words_exist_in_both_languages()
    {
        const string prefix = "\"main.";
        foreach (var key in new[] { "sign_in_request", "sign_in_reason", "sign_in_done", "sign_in_typed_in_the_window" })
        {
            foreach (var file in new[] { "en.json", "th.json" })
            {
                var catalog = Catalog(file);
                Assert.Contains($"{prefix}{key}\":", catalog);
                using var parsed = JsonDocument.Parse(catalog);
                Assert.True(parsed.RootElement.TryGetProperty($"main.{key}", out var text), $"{file} is missing main.{key}");
                Assert.NotEqual("", text.GetString());
            }
        }
    }
}
