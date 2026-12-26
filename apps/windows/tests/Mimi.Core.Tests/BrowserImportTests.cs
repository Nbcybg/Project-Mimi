using Mimi.Core.Desktop;
using Mimi.Tests;

namespace Mimi.Core.Tests;

/// <summary>Importing from other browsers, on made-up profiles: what is found, what is read, and what is left alone.</summary>
public sealed class BrowserImportTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private readonly string home = Directory.CreateTempSubdirectory("mimi-import-test-").FullName;

    private string Local => Path.Combine(home, "Local");
    private string Roaming => Path.Combine(home, "Roaming");
    private string EdgeRoot => Path.Combine(Local, "Microsoft", "Edge", "User Data");

    public void Dispose() => Directory.Delete(home, true);

    private void Edge(string profile, string rows = "") => SqliteFixture.Write(Path.Combine(EdgeRoot, profile, "History"), SqliteFixture.ChromiumPages + rows);

    private BrowserSource Firefox(string cookies = "", string pages = "")
    {
        var folder = Path.Combine(Roaming, "Mozilla", "Firefox", "Profiles", "ab12cd.default-release");
        SqliteFixture.Write(Path.Combine(folder, "cookies.sqlite"), SqliteFixture.FirefoxCookies + cookies);
        SqliteFixture.Write(Path.Combine(folder, "places.sqlite"), SqliteFixture.FirefoxPages + pages);
        return BrowserImport.Detect(Local, Roaming).Single(source => source.CanReadCookies);
    }

    [Fact]
    public void A_computer_without_browsers_has_nothing_to_import() => Assert.Empty(BrowserImport.Detect(Local, Roaming, Path.Combine(home, "none")));

    [Fact]
    public void Finds_the_browsers_that_are_there_and_says_whose_cookies_can_be_read()
    {
        Edge("Profile 1");
        Edge("Guest Profile"); // not a person's profile
        Directory.CreateDirectory(Path.Combine(Local, "Google", "Chrome", "User Data", "Default")); // never used: no history
        SqliteFixture.Write(Path.Combine(Roaming, "Opera Software", "Opera Stable", "History"), SqliteFixture.ChromiumPages);
        Firefox();
        Assert.Equal([("Microsoft Edge", false), ("Opera", false), ("Mozilla Firefox", true)], BrowserImport.Detect(Local, Roaming).Select(source => (source.Name, source.CanReadCookies)));
    }

    [Fact]
    public void Several_profiles_carry_the_names_the_person_gave_them()
    {
        Edge("Default");
        Edge("Profile 1");
        File.WriteAllText(Path.Combine(EdgeRoot, "Local State"), """{"profile":{"info_cache":{"Default":{"name":"ส่วนตัว"},"Profile 1":{"name":"Work"}}}}""");
        Assert.Equal(["Microsoft Edge · ส่วนตัว", "Microsoft Edge · Work"], BrowserImport.Detect(Local, Roaming).Select(source => source.Name));
        File.WriteAllText(Path.Combine(EdgeRoot, "Local State"), "not json");
        Assert.Equal(["Microsoft Edge · Default", "Microsoft Edge · Profile 1"], BrowserImport.Detect(Local, Roaming).Select(source => source.Name));
    }

    [Fact]
    public void The_firefox_of_an_older_mimi_is_offered_too()
    {
        var earlier = Path.Combine(home, "workspace-browser", "0123");
        SqliteFixture.Write(Path.Combine(earlier, "cookies.sqlite"), SqliteFixture.FirefoxCookies);
        var source = Assert.Single(BrowserImport.Detect(Local, Roaming, earlier, "Earlier"));
        Assert.Equal(("Earlier", true), (source.Name, source.CanReadCookies));
    }

    [Fact]
    public void Reads_history_of_both_kinds_newest_first_and_only_web_pages()
    {
        Edge("Default", """
            INSERT INTO urls (url, title, visit_count, last_visit_time) VALUES
              ('https://old.example/', 'Old', 2, 13344473600000000), ('https://new.example/', 'ใหม่', 5, 13344473700000000), ('edge://settings/', 'Settings', 9, 13344473800000000);
            INSERT INTO urls (url, title, visit_count, hidden, last_visit_time) VALUES ('https://frame.example/', '', 1, 1, 13344473900000000);
            """);
        Assert.Equal([new("https://new.example/", "ใหม่", 5, 1_700_000_100), new("https://old.example/", "Old", 2, 1_700_000_000)], BrowserImport.History(BrowserImport.Detect(Local, Roaming)[0]));

        var firefox = Firefox(pages: "INSERT INTO moz_places (url, title, visit_count, last_visit_date) VALUES ('https://a.example/', NULL, 1, 1700000000000000), ('https://bookmark.example/', 'Never opened', 0, NULL);");
        Assert.Equal([new("https://a.example/", "", 1, 1_700_000_000)], BrowserImport.History(firefox));
    }

    [Fact]
    public void Reads_a_history_that_the_browser_has_open_and_leaves_it_as_it_was()
    {
        Edge("Default", "INSERT INTO urls (url, title, visit_count, last_visit_time) VALUES ('https://a.example/', 'A', 1, 13344473600000000);");
        var file = Path.Combine(EdgeRoot, "Default", "History");
        var before = File.ReadAllBytes(file);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) Assert.Single(BrowserImport.History(BrowserImport.Detect(Local, Roaming)[0]));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Takes_good_cookies_of_firefox_and_not_expired_or_container_ones()
    {
        var source = Firefox("""
            INSERT INTO moz_cookies (name, value, host, path, expiry, isSecure, isHttpOnly, sameSite) VALUES
              ('sid', 'v1', '.shop.example', '/', 1900000000, 1, 1, 0), ('ms', 'v2', 'app.example', '/x', 1900000000000, 0, 0, 2), ('gone', 'v3', 'app.example', '/', 1700000000, 0, 0, 256);
            INSERT INTO moz_cookies (originAttributes, name, value, host, path, expiry, isSecure, isHttpOnly, sameSite) VALUES ('^userContextId=2', 'work', 'v4', 'app.example', '/', 1900000000, 0, 0, 1);
            """);
        Assert.Equal([new(".shop.example", "/", "sid", "v1", 1_900_000_000, true, true, "none"), new("app.example", "/x", "ms", "v2", 1_900_000_000, false, false, "strict")], BrowserImport.FirefoxCookies(source, Now));
    }

    [Fact]
    public void Does_not_try_the_cookies_that_edge_locks()
    {
        Edge("Default");
        SqliteFixture.Write(Path.Combine(EdgeRoot, "Default", "Network", "Cookies"), "CREATE TABLE cookies (name TEXT);");
        Assert.Throws<IOException>(() => BrowserImport.FirefoxCookies(BrowserImport.Detect(Local, Roaming)[0], Now));
    }

    [Fact]
    public void A_broken_file_is_an_io_error_not_a_crash()
    {
        var source = Firefox();
        File.WriteAllText(Path.Combine(source.Folder, "cookies.sqlite"), new string('x', 5000));
        Assert.Throws<IOException>(() => BrowserImport.FirefoxCookies(source, Now));
        File.Delete(Path.Combine(source.Folder, "places.sqlite"));
        Assert.Throws<FileNotFoundException>(() => BrowserImport.History(source));
    }

    [Fact]
    public void Reads_an_exported_cookies_txt()
    {
        var text = "# Netscape HTTP Cookie File\r\n.shop.example\tTRUE\t/\tTRUE\t1900000000\tsid\tv1\r\n#HttpOnly_app.example\tFALSE\t/\tFALSE\t0\ts\tv2\r\napp.example\tFALSE\t/\tFALSE\t1700000000\told\tv3\r\n";
        Assert.Equal([new(".shop.example", "/", "sid", "v1", 1_900_000_000, true, false, "lax"), new("app.example", "/", "s", "v2", 0, false, true, "lax")], BrowserImport.CookieFile(text, Now));
    }

    [Fact]
    public void Reads_the_json_of_a_cookie_extension()
    {
        var cookie = Assert.Single(BrowserImport.CookieFile("""[{"domain":".shop.example","name":"sid","value":"v1","path":"/","secure":true,"httpOnly":true,"sameSite":"no_restriction","expirationDate":1900000000.25}]""", Now));
        Assert.Equal(new(".shop.example", "/", "sid", "v1", 1_900_000_000, true, true, "none"), cookie);
        Assert.DoesNotContain("v1", cookie.ToString());
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("[{]")]
    [InlineData("[]")]
    public void Another_file_is_refused(string text) => Assert.Throws<FormatException>(() => BrowserImport.CookieFile(text, Now));

    [Theory]
    [InlineData(".accounts.shop.example", "shop.example")]
    [InlineData("www.shop.co.th", "shop.co.th")]
    [InlineData("localhost", "localhost")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    public void A_site_is_what_a_person_calls_it(string host, string site) => Assert.Equal(site, BrowserImport.Site(host));

    [Fact]
    public void The_history_offers_pages_while_typing_and_is_kept_and_cleared()
    {
        var file = Path.Combine(home, "h", "history.json");
        var history = new BrowserHistory(file);
        Assert.Equal(2, history.Add([new("https://www.mail.example/", "Inbox", 3, 10), new("https://other.example/mail", "ข่าว", 50, 20), new("file:///c:/x.html", "x", 1, 1)]));
        Assert.Equal(0, history.Add([new("https://www.mail.example/", "Inbox", 3, 10)]));
        history.Visit("https://docs.example/", "คู่มือ Mimi", Now);
        Assert.Equal(["https://www.mail.example/", "https://other.example/mail"], history.Suggest("mail").Select(page => page.Url));
        Assert.Equal("https://docs.example/", Assert.Single(history.Suggest("คู่มือ mimi")).Url);
        Assert.Empty(history.Suggest(" "));
        history.Save();
        var again = new BrowserHistory(file);
        Assert.Equal(3, again.Count);
        again.Clear();
        Assert.False(File.Exists(file));
        File.WriteAllText(file, "broken");
        Assert.Equal(0, new BrowserHistory(file).Count);
    }
}
