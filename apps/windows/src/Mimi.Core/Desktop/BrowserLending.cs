namespace Mimi.Core.Desktop;

/// <summary>Where the native messaging host of the browser lending extension is registered.</summary>
public static class BrowserLending
{
    public const string HostName = "app.mimi.browser";

    /// <summary>The marker the app checks before registering again on the next connect.</summary>
    public static string WrapperPath(string home) => Path.Combine(home, ".mimi", "browser-lending", $"{HostName}.cmd");

    /// <summary>The installer sits beside the PC agent's entry, in both packaged and source layouts.</summary>
    public static string? InstallScript(string? entry) =>
        entry is null ? null : Path.Combine(Path.GetDirectoryName(entry)!, "browser-lending", "install.ts");
}
