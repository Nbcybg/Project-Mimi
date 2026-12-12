namespace Mimi.Core.Desktop;

/// <summary>
/// A link that came from the server before the app hands it to Windows. Only a web address may be opened:
/// with UseShellExecute anything else (a path, another scheme) starts whatever Windows ties to it.
/// </summary>
public static class WebLinks
{
    /// <summary>The address to open, or null when the link is not http(s).</summary>
    public static string? Safe(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && url.Host.Length > 0
            ? url.AbsoluteUri
            : null;
}
