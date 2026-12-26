namespace Mimi.Core.Net;

/// <summary>Checks a server address the way the Electron app did (packages/desktop/remote-lib.cjs normalizeServerUrl).</summary>
public static class ServerAddress
{
    private static readonly HashSet<string> LocalHosts = new(StringComparer.OrdinalIgnoreCase) { "localhost", "127.0.0.1", "[::1]", "::1" };

    public static bool IsLocal(Uri url) => LocalHosts.Contains(url.Host) || url.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Only an origin; https, except a server on this computer. A bare host gets https:// (this computer: http://).
    /// Throws <see cref="FormatException"/> with a message for the person.
    /// </summary>
    public static string Normalize(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) throw new FormatException(Loc.T("connect.enter_the_server_address_e_g"));
        var bare = !text.Contains("://", StringComparison.Ordinal);
        if (bare) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Host.Length == 0) throw new FormatException(Loc.T("connect.invalid_address_enter_it_like_https"));
        if (bare && IsLocal(url)) url = new Uri("http" + url.AbsoluteUri[5..]);
        if (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && IsLocal(url)))
        {
            throw new FormatException(Loc.T("connect.must_be_https_http_works_only"));
        }
        if (url.UserInfo.Length > 0) throw new FormatException(Loc.T("connect.the_address_must_not_contain_a"));
        return url.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>The socket of a server: ws(s)://host/ws.</summary>
    public static Uri WebSocketUrl(string server)
    {
        var builder = new UriBuilder(new Uri(new Uri(server), "/ws"));
        builder.Scheme = builder.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        if (builder.Uri.IsDefaultPort) builder.Port = -1;
        return builder.Uri;
    }
}
