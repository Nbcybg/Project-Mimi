namespace Mimi.Core.Desktop;

/// <summary>
/// "เบราว์เซอร์ในตัว" ของ Workspace: หน้าต่างจริงของเบราว์เซอร์ที่เลือก (Firefox / Edge / Chrome) เปิดด้วย
/// โปรไฟล์ของ Mimi — Gecko ไม่มีตัวฝังแบบ official สำหรับ WinUI (WebView2 เป็น Chromium เท่านั้น) จึงเป็น
/// โหมดเปิดหน้าต่างแยกแทนการฝัง คนใช้เลือก engine ได้ในแผง และ WebView2 ยังเป็นตัวเลือกหนึ่ง
/// แยกจากเบราว์เซอร์ของ agent (AgentBrowser — CDP ของ Edge/Chrome เท่านั้น) ซึ่งเป็นหน้าต่างที่ agent ขับเอง
/// </summary>
public static class HumanBrowser
{
    /// <summary>engine id → ชื่อที่แสดง ("webview2" = ฝังในแผงเหมือนเดิม)</summary>
    public static IReadOnlyList<(string Engine, string Label)> Engines =>
    [
        ("webview2", Loc.T("workspace.in_the_panel_webview2")),
        ("firefox", "Firefox"),
        ("edge", "Edge"),
        ("chrome", "Chrome"),
    ];

    /// <summary>engine ที่รู้จัก (เก็บลง config ได้)</summary>
    public static bool Known(string? engine) => engine is not null && Engines.Any(entry => entry.Engine == engine);

    /// <summary>โปรแกรมของ engine ที่ติดตั้งไว้บนเครื่อง หรือ null เมื่อไม่มี (MIMI_BROWSER_PATH ใช้ override ได้)</summary>
    public static string? Find(string engine, Func<string, string?> env, Func<string, bool> exists)
    {
        if (engine is not ("firefox" or "edge" or "chrome")) return null;
        if (env("MIMI_BROWSER_PATH") is { Length: > 0 } forced && exists(forced)) return forced;
        return Candidates(engine, env).FirstOrDefault(exists);
    }

    private static IEnumerable<string> Candidates(string engine, Func<string, string?> env)
    {
        var programFiles86 = env("ProgramFiles(x86)") ?? "";
        var programFiles = env("ProgramFiles") ?? "";
        var local = env("LOCALAPPDATA") ?? "";
        return engine switch
        {
            "firefox" =>
            [
                Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe"),
                Path.Combine(programFiles86, "Mozilla Firefox", "firefox.exe"),
                Path.Combine(local, "Mozilla Firefox", "firefox.exe"),
            ],
            "edge" =>
            [
                Path.Combine(programFiles86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe"),
            ],
            "chrome" =>
            [
                Path.Combine(programFiles86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            ],
            _ => [],
        };
    }

    /// <summary>คำสั่งเปิดหน้าต่างด้วยโปรไฟล์ของ Mimi — ล็อกอินเองในหน้าต่างนั้น cookie อยู่หลังปิด (Firefox ใช้ -no-remote จึงไม่ปนกับโปรไฟล์ประจำของเครื่อง)</summary>
    public static IReadOnlyList<string> Arguments(string engine, string profileDir, string address)
    {
        if (engine == "firefox") return ["-profile", profileDir, "-no-remote", address];
        return [$"--user-data-dir={profileDir}", "--no-first-run", "--no-default-browser-check", "--disable-sync", address];
    }
}
