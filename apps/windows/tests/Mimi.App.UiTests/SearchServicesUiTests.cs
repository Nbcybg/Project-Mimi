using System.Net;
using System.Net.Sockets;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Mimi.App.UiTests;

/// <summary>Hub → Search services in the window: the list, a service of one's own tried before it is stored, choosing and removing it.</summary>
public sealed partial class SignInChatMusicTests
{
    /// <summary>A search service on this computer, answering as SearXNG does; /off refuses, as one without its JSON format.</summary>
    private static (HttpListener Listener, string Address) FakeSearch()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var call = await listener.GetContextAsync();
                    var refused = call.Request.Url!.AbsolutePath.StartsWith("/off", StringComparison.Ordinal);
                    call.Response.StatusCode = refused ? 403 : 200;
                    var words = call.Request.QueryString["q"] ?? "";
                    var body = refused ? "Forbidden" : $$"""{"results":[{"title":"ผลแรกของ {{words}}","url":"https://example.com/1","content":"ข้อความย่อที่ยาวพอจะขึ้นบรรทัดใหม่ในหน้าต่างแคบ เพื่อดูว่าอ่านง่ายหรือไม่"},{"title":"ผลที่สอง","url":"https://example.com/2","content":"สั้น"}]}""";
                    call.Response.OutputStream.Write(Encoding.UTF8.GetBytes(body));
                    call.Response.Close();
                }
                catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        });
        return (listener, $"http://127.0.0.1:{port}");
    }

    [CoreFact]
    public void A_search_service_of_ones_own_is_tried_stored_chosen_and_removed()
    {
        var (listener, address) = FakeSearch();
        using var _ = listener;
        var window = Launch();
        SignIn(window);
        ById(window, "MoreButton").AsButton().Invoke();
        MenuItem(window, "ของกลาง");
        // A wide window has the hub's pages in a row of tabs instead of cards.
        Press(Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("hubcard-search")) ?? window.FindFirstDescendant(cf => cf.ByAutomationId("tab-search")), "the page of search services"));
        Press(Retry(() => window.FindFirstDescendant(cf => cf.ByAutomationId("search-row-serper")), "the list of services", 30));
        Thread.Sleep(600);
        Shot(window, "search-key-form");
        Press(ById(window, "CloseButton"));
        Thread.Sleep(500);
        Shot(window, "search-list");

        Press(ById(window, "search-row-bing"));
        Thread.Sleep(600);
        Shot(window, "search-bing");
        DialogButton(window, "DataForSEO");
        Retry(() => TextContaining(window, "API password"), "the login form", 30);
        Thread.Sleep(600);
        Shot(window, "search-login-form");
        Press(ById(window, "CloseButton"));
        Thread.Sleep(500);

        ById(window, "add-search").AsButton().Invoke();
        Type(DialogField(window, "ชื่อ"), "ค้นทดสอบ");
        Type(DialogField(window, "ที่อยู่"), address + "/off");
        DialogButton(window, "บันทึก");
        // Refused by the service: the form is back with what was typed, and says what to do.
        Retry(() => TextContaining(window, "ให้เปิด json"), "the reason in words", 30);
        Shot(window, "search-refused");
        Type(DialogField(window, "ที่อยู่"), address);
        DialogButton(window, "บันทึก");

        AutomationElement? Row() => window.FindFirstDescendant(cf => cf.ByName("ค้นทดสอบ").And(cf.ByControlType(ControlType.Button)));
        Press(Retry(Row, "the new service", 30));
        Thread.Sleep(600);
        Shot(window, "search-own-form");
        DialogButton(window, "ลองค้น");
        Type(DialogField(window, "คำค้น"), "แมว");
        DialogButton(window, "ตกลง");
        Retry(() => TextContaining(window, "ผลแรกของ แมว"), "the results", 30);
        Thread.Sleep(500);
        Shot(window, "search-results");
        Press(ById(window, "CloseButton"));

        Press(Retry(Row, "the service again", 30));
        DialogButton(window, "ลบรายการนี้…");
        DialogButton(window, "ตกลง");
        Retry(() => Row() is null ? window : null, "the service gone", 30);
        Shot(window, "search-removed");
    }
}
