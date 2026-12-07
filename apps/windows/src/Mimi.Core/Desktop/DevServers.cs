using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mimi.Core.Desktop;

/// <summary>A script of a project that starts a dev server: what to type and the port it most likely listens on.</summary>
public sealed record DevServer(string Script, string Command, int Port);

/// <summary>Reads package.json for the scripts that start a dev server (the browser pane offers them when it has no page).</summary>
public static partial class DevServers
{
    private static readonly string[] Names = ["dev", "start", "serve"];

    /// <summary>The dev, start and serve scripts of a package.json, in that order; a text that is not a package.json gives none.</summary>
    public static IReadOnlyList<DevServer> Detect(string packageJson)
    {
        try
        {
            using var document = JsonDocument.Parse(packageJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object) return [];
            var found = new List<DevServer>();
            foreach (var name in Names)
                if (scripts.TryGetProperty(name, out var script) && script.ValueKind == JsonValueKind.String && script.GetString() is { Length: > 0 } text)
                    found.Add(new DevServer(name, name == "start" ? "npm start" : $"npm run {name}", Port(text)));
            return found;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The port named in the script (--port 4000, -p 4000, PORT=4000), else the usual one of the tool it runs.</summary>
    public static int Port(string script)
    {
        var named = NamedPort().Match(script);
        if (named.Success && int.TryParse(named.Groups[1].Value, out var port) && port is > 0 and < 65536) return port;
        var lower = script.ToLowerInvariant();
        if (lower.Contains("vite")) return 5173;
        if (lower.Contains("astro")) return 4321;
        if (lower.Contains("webpack")) return 8080;
        return 3000;
    }

    [GeneratedRegex(@"(?:--port[= ]|-p[= ]|PORT=)(\d{2,5})")]
    private static partial Regex NamedPort();
}
