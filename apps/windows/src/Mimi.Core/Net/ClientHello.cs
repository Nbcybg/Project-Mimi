using System.Text.Json.Nodes;
using Mimi.Core.Protocol;

namespace Mimi.Core.Net;

/// <summary>
/// The <c>hello</c> this socket sends: <see cref="ClientFrames.Hello"/> plus the API 3 capabilities of
/// docs/native/realtime.md §9.1 that this app really handles. A core before API 3 ignores <c>caps</c>
/// (and an <c>api</c> above its own), so the same hello works with an old core.
/// </summary>
public static class ClientHello
{
    /// <summary>The API a core needs to see before it reads <c>caps</c> (realtime.md §9.1).</summary>
    public const int CapsApi = 3;

    /// <summary>The core puts a <c>chat-send</c> marked <c>first</c> ahead of its queue and stops the turn named in <c>stops</c>.</summary>
    public const string SendFirst = "send-first";

    /// <summary>
    /// What this app can take. Left out on purpose: <c>chat-subscribe</c> — the attention board and the
    /// tray need <c>chat-event</c>s (permission questions, answers) of chats that are not on screen —
    /// and <c>notify-only</c>, which is for a background service, not the app.
    /// </summary>
    public static readonly IReadOnlyList<string> Caps = ["chat-delta", "welcome-lite", "upload-resume", "image-width", "thinking", SendFirst];

    public static string Frame(string token, string appVersion)
    {
        var json = JsonNode.Parse(ClientFrames.Hello(token, appVersion))!.AsObject();
        var client = json["client"] as JsonObject ?? [];
        client["api"] = Math.Max(ClientApi.Version, CapsApi);
        var caps = new JsonArray();
        foreach (var cap in Caps) caps.Add(cap);
        client["caps"] = caps;
        json["client"] = client;
        return json.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
