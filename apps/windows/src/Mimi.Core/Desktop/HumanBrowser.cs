namespace Mimi.Core.Desktop;

/// <summary>
/// "เบราว์เซอร์ในตัว" ของ Workspace: หน้าต่างจริงของ Firefox เปิดด้วยโปรไฟล์ของ Mimi — Gecko ไม่มีตัวฝังแบบ
/// official สำหรับ WinUI จึงเป็นหน้าต่างแยก; ใช้ Firefox อย่างเดียว (Chromium กิน RAM มาก จึงเอา WebView2 / Edge / Chrome ออกจากแผงนี้)
/// แยกจากเบราว์เซอร์ของ agent (AgentBrowser — CDP ของ Edge/Chrome หรือ geckodriver ของ Firefox) ซึ่งเป็นหน้าต่างที่ agent ขับเอง
/// </summary>
public static class HumanBrowser
{
    /// <summary>The only engine of the Workspace browser; the id is what config.json stores.</summary>
    public const string Engine = "firefox";

    /// <summary>The name shown for it.</summary>
    public const string Label = "Firefox";

    /// <summary>engine ที่รู้จัก (เก็บลง config ได้)</summary>
    public static bool Known(string? engine) => engine == Engine;

    /// <summary>Firefox ที่ติดตั้งไว้บนเครื่อง หรือ null เมื่อไม่มี (MIMI_BROWSER_PATH ใช้ override ได้)</summary>
    public static string? Find(string engine, Func<string, string?> env, Func<string, bool> exists)
    {
        if (engine != Engine) return null;
        if (env("MIMI_BROWSER_PATH") is { Length: > 0 } forced && exists(forced)) return forced;
        return Candidates(env).FirstOrDefault(exists);
    }

    private static IEnumerable<string> Candidates(Func<string, string?> env)
    {
        var programFiles86 = env("ProgramFiles(x86)") ?? "";
        var programFiles = env("ProgramFiles") ?? "";
        var local = env("LOCALAPPDATA") ?? "";
        return
        [
            Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe"),
            Path.Combine(programFiles86, "Mozilla Firefox", "firefox.exe"),
            Path.Combine(local, "Mozilla Firefox", "firefox.exe"),
        ];
    }

    /// <summary>
    /// คำสั่งเปิด Firefox ด้วยโปรไฟล์ของ Mimi — ล็อกอินเองในหน้าต่างนั้น cookie อยู่หลังปิด
    /// เปิดครั้งแรกใช้ -no-remote จึงไม่ปนกับโปรไฟล์ประจำของเครื่อง; ถ้าโปรไฟล์นี้เปิดอยู่แล้ว (<paramref name="running"/>)
    /// คำสั่งเดียวกันโดยไม่มี -no-remote จะส่งที่อยู่ไปเปิดเป็นแท็บใหม่ในหน้าต่างเดิม
    /// </summary>
    public static IReadOnlyList<string> Arguments(string profileDir, string address, bool running) =>
        running ? ["-profile", profileDir, "-new-tab", address] : ["-profile", profileDir, "-no-remote", address];
}
