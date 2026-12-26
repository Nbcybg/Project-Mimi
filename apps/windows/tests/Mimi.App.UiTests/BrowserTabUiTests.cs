using System.Net;
using System.Text;
using Mimi.Tests;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Mimi.App.UiTests;

/// <summary>
/// The page in the Browser tab. It is served by the test itself and reports what reached it (typed text, clicks, scrolling), so that the
/// keyboard and the mouse are checked where they matter: in the page, not in a picture of it.
/// </summary>
public sealed partial class SignInChatMusicTests
{
    private sealed class ReportingPage : IDisposable
    {
        private readonly HttpListener listener = new();
        public volatile string Text = "", Asked = "", Cookies = "";
        public volatile int Clicks, Scrolled;
        private int last;
        public string Address { get; }

        public ReportingPage()
        {
            var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            free.Start();
            Address = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}/";
            free.Stop();
            listener.Prefixes.Add(Address);
            listener.Start();
            _ = Task.Run(Serve);
        }

        private async Task Serve()
        {
            const string page = """
                <!doctype html><meta charset="utf-8"><title>Panel test</title>
                <style>body{margin:0;background:#cfe8ff;font:16px sans-serif;height:4000px}textarea{position:fixed;left:0;top:0;width:100%;height:45vh;box-sizing:border-box}</style>
                <textarea id="t" placeholder="type here"></textarea><p style="margin-top:55vh"><a id="next" href="/two" target="_blank">second page</a></p>
                <script>
                let clicks=0,at=0;const tell=()=>fetch('/report',{method:'POST',body:JSON.stringify({at:++at,text:t.value,clicks,scroll:Math.round(scrollY)})});
                t.oninput=tell;onclick=()=>{clicks++;tell()};onscroll=tell;
                </script>
                """;
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    if (context.Request.HttpMethod == "POST")
                    {
                        using var said = System.Text.Json.JsonDocument.Parse(await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync());
                        // Reports can overtake each other: only one newer than the last counts.
                        if (said.RootElement.GetProperty("at").GetInt32() is var at && at > last)
                        {
                            last = at;
                            Text = said.RootElement.GetProperty("text").GetString() ?? "";
                            Clicks = said.RootElement.GetProperty("clicks").GetInt32();
                            Scrolled = said.RootElement.GetProperty("scroll").GetInt32();
                        }
                    }
                    else
                    {
                        Asked = context.Request.Url!.AbsolutePath is "/favicon.ico" ? Asked : context.Request.Url.AbsolutePath;
                        last = 0;
                        Cookies = context.Request.Headers["Cookie"] ?? "";
                        context.Response.ContentType = "text/html; charset=utf-8";
                        await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(page));
                    }
                    context.Response.Close();
                }
                catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or IOException or System.Text.Json.JsonException)
                {
                    // A request the browser gave up (it does while a page loads) ends that request, not the page.
                }
            }
        }

        public void Dispose() => listener.Close();
    }

    /// <summary>The text field inside the address box (the box itself is the list of suggestions around it).</summary>
    private static TextBox AddressBox(Window workspace) =>
        Retry(() => ById(workspace, "WorkspaceUrl").FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)), "the address field").AsTextBox();

    [CoreFact]
    public void Importing_shows_the_browsers_found_and_takes_the_ticked_sites_cookies_and_history()
    {
        // Made-up browsers in the test's own home: the real ones of this computer are not looked at.
        SqliteFixture.Write(Path.Combine(home, "Local", "Microsoft", "Edge", "User Data", "Default", "History"), SqliteFixture.ChromiumPages
            + "INSERT INTO urls (url, title, visit_count, last_visit_time) VALUES ('https://edge-page.example/', 'หน้าจาก Edge', 4, 13344473600000000);");
        var firefox = Path.Combine(home, "Roaming", "Mozilla", "Firefox", "Profiles", "ab12.default-release");
        SqliteFixture.Write(Path.Combine(firefox, "places.sqlite"), SqliteFixture.FirefoxPages);
        SqliteFixture.Write(Path.Combine(firefox, "cookies.sqlite"), SqliteFixture.FirefoxCookies
            + "INSERT INTO moz_cookies (name, value, host, path, expiry, isSecure, isHttpOnly, sameSite) VALUES ('signedin', 'yes', 'localhost', '/', 4000000000, 0, 1, 256), ('other', 'no', '.not-ticked.example', '/', 4000000000, 0, 0, 1);");
        using var page = new ReportingPage();
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "Workspace");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);
        PressTab(workspace, "browser");
        Press(ById(workspace, "WorkspaceImportOpen"));
        var edge = ById(workspace, "WorkspaceImportHistory-edge:Default");
        Assert.Null(Find(workspace, "WorkspaceImportCookies-edge:Default")); // Edge locks its cookies
        ScreenShot(workspace, "ws-import-1");
        Press(edge);
        Press(ById(workspace, "WorkspaceImportCookies-firefox:ab12.default-release"));
        ByName(workspace, "ถัดไป").Click();
        var sites = ById(workspace, "WorkspaceImportSites");
        ScreenShot(workspace, "ws-import-2");
        Retry(() => sites.FindFirstDescendant(cf => cf.ByName("localhost")), "the site localhost").Click();
        Thread.Sleep(300);
        ByName(workspace, "นำเข้า").Click();
        Retry(() => TextContaining(workspace, "คุกกี้ 1 รายการจาก 1 เว็บ และประวัติใหม่ 1 หน้า"), "what was imported", 30);
        ScreenShot(workspace, "ws-import-3");
        ByName(workspace, "ปิด").Click();
        Thread.Sleep(600);

        // The page's server gets the cookie, and typing offers the imported page
        AddressBox(workspace).Text = page.Address;
        Press(ById(workspace, "WorkspaceGo"));
        Retry(() => page.Asked == "/" ? workspace : null, "the page asked for", 30);
        Assert.Equal("signedin=yes", page.Cookies);
        AddressBox(workspace).Click();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("edge-pa");
        Retry(() => workspace.Automation.GetDesktop().FindFirstDescendant(cf => cf.ByName("หน้าจาก Edge — https://edge-page.example/")), "the imported page among the suggestions", 10);
        ScreenShot(workspace, "ws-import-suggest");
        workspace.Close();
    }

    [CoreFact]
    public void The_browser_tab_shows_a_page_inside_takes_thai_text_goes_back_and_can_be_drawn_on()
    {
        using var page = new ReportingPage();
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "Workspace");
        var workspace = Retry(() => app!.GetAllTopLevelWindows(automation).FirstOrDefault(top => top.Title == "Mimi Workspace"), "the Workspace window", 30);
        workspace.SetForeground();
        LeaveHome(workspace);
        // The terminal first: its engine and the page's have to live side by side.
        PressTab(workspace, "terminal");
        Thread.Sleep(2500);
        PressTab(workspace, "browser");
        ScreenShot(workspace, "ws-browser-card");
        AddressBox(workspace).Text = page.Address;
        Press(ById(workspace, "WorkspaceGo"));
        var web = ById(workspace, "WorkspaceWeb", 30);
        for (var wait = 0; wait < 60 && page.Asked != "/"; wait++) Thread.Sleep(250);
        if (page.Asked != "/")
        {
            ScreenShot(workspace, "ws-browser-failed");
            Assert.Fail($"the page was not asked for; the card says: {TextContaining(workspace, "เปิดไม่ได้")?.Name}");
        }
        Thread.Sleep(1500);
        ScreenShot(workspace, "ws-browser-page");
        // Nothing but the app's own window: the page is a part of it.
        Assert.True(workspace.BoundingRectangle.Contains(web.BoundingRectangle), "the page lies in the window");

        System.Drawing.Point InPage(double down)
        {
            var at = web.BoundingRectangle;
            return new System.Drawing.Point(at.X + at.Width / 2, at.Y + (int)(at.Height * down));
        }
        void PageSays(string text)
        {
            for (var wait = 0; wait < 50 && page.Text != text; wait++) Thread.Sleep(200);
            Assert.Equal(text, page.Text);
        }
        Mouse.Click(InPage(0.2));
        Thread.Sleep(300);
        Keyboard.Type("สวัสดีที่นี่");
        PageSays("สวัสดีที่นี่");
        var box = ById(workspace, "WorkspaceComposer");
        box.Click();
        Thread.Sleep(300);
        Keyboard.Type("กลับมาที่แชต");
        Retry(() => box.AsTextBox().Text.Contains("กลับมาที่แชต", StringComparison.Ordinal) ? workspace : null, "Thai text in the chat box", 10);
        Mouse.Click(InPage(0.2));
        Thread.Sleep(300);
        Keyboard.Press(VirtualKeyShort.END);
        Keyboard.Type("อีก");
        PageSays("สวัสดีที่นี่อีก");
        var low = InPage(0.9);
        MoveInput(low.X, low.Y - 8);
        MoveInput(low.X, low.Y);
        Thread.Sleep(300);
        Wheel(-3);
        for (var wait = 0; wait < 25 && page.Scrolled == 0; wait++) Thread.Sleep(200);
        if (page.Scrolled == 0) ScreenShot(workspace, "ws-browser-not-scrolled");
        Assert.True(page.Scrolled > 0, $"the page scrolled; pointer at {Mouse.Position}, page at {web.BoundingRectangle}");
        Wheel(20);
        Thread.Sleep(500);
        ScreenShot(workspace, "ws-browser-typed");

        // Follows the panel, and is still there after another tab
        var before = web.BoundingRectangle.Width;
        var bar = ById(workspace, "WorkspaceDockBar").BoundingRectangle;
        DragMouse(bar.X + bar.Width / 2, bar.Y + bar.Height / 2, bar.X + bar.Width / 2 - 90, bar.Y + bar.Height / 2);
        Retry(() => web.BoundingRectangle.Width > before + 40 ? workspace : null, "the page as wide as the dragged panel", 10);
        PressTab(workspace, "files");
        Thread.Sleep(500);
        PressTab(workspace, "browser");
        Thread.Sleep(500);
        Assert.Equal("สวัสดีที่นี่อีก", page.Text);

        // The shortcut list is drawn over the page
        Press(ById(workspace, "WorkspaceShortcuts"));
        Thread.Sleep(800);
        ScreenShot(workspace, "ws-browser-shortcuts");
        Keyboard.Press(VirtualKeyShort.ESCAPE);
        Thread.Sleep(500);

        // A link for a new tab opens here, and Back returns
        // By its place (55% down, at the left): the page's own elements are not always in the window's tree.
        Mouse.Click(new System.Drawing.Point(web.BoundingRectangle.X + 40, InPage(0.562).Y));
        Retry(() => page.Asked == "/two" ? workspace : null, "the second page", 15);
        Retry(() => AddressBox(workspace).Text.EndsWith("/two", StringComparison.Ordinal) ? workspace : null, "its address in the bar", 10);
        Assert.Equal(2, app!.GetAllTopLevelWindows(automation).Length);
        Press(Retry(() => ById(workspace, "WorkspaceBack") is { IsEnabled: true } back ? back : null, "Back", 10));
        Retry(() => AddressBox(workspace).Text == page.Address ? workspace : null, "the first address again", 10);

        // The menu, over the page
        Press(ById(workspace, "WorkspaceBrowserMenu"));
        Retry(() => app_find(workspace, "WorkspaceBrowserMenu-external"), "Open in this computer's browser");
        ScreenShot(workspace, "ws-browser-menu");
        Keyboard.Press(VirtualKeyShort.ESCAPE);
        Thread.Sleep(400);

        // Draw on a picture of the page
        Press(ById(workspace, "WorkspaceAnnotate"));
        Retry(() => app_find(workspace, "AnnotateSelect"), "the select tool", 20);
        Assert.NotNull(app_find(workspace, "AnnotateRectangle"));
        var address = ById(workspace, "WorkspaceUrl").BoundingRectangle;
        int x = address.X + 20, y = address.Y + 140;
        Press(app_find(workspace, "AnnotatePen")!);
        DragMouse(x, y, x + 120, y + 40);
        Press(app_find(workspace, "AnnotateRectangle")!);
        DragMouse(x, y + 90, x + 140, y + 150);
        Press(app_find(workspace, "AnnotateText")!);
        Mouse.Click(new System.Drawing.Point(x + 20, y + 200));
        Retry(() => app_find(workspace, "AnnotateTextBox"), "the text box", 10);
        Keyboard.Type("ตรงนี้");
        Keyboard.Press(VirtualKeyShort.ENTER);
        Thread.Sleep(500);
        Assert.Null(app_find(workspace, "AnnotateTextBox"));
        ScreenShot(workspace, "ws-browser-annotate");
        Press(app_find(workspace, "AnnotateClose")!);
        Retry(() => app_find(workspace, "AnnotateSelect") is { IsOffscreen: true } or null ? workspace : null, "the drawing closed");
        workspace.Close();
    }
}
