using System.Text.Json.Nodes;
using Mimi.Core.Protocol;

namespace Mimi.Core.Net;

/// <summary>
/// The WP2 cancel frame (docs/native/realtime.md §9.8). It lives here because the Protocol
/// builders are outside this work's files; the wire format is the documented one.
/// It is deliberately tiny: a cancel must not wait behind a big <c>welcome</c>.
/// </summary>
public static class CancelFrames
{
    /// <summary>"cancel this one message", answered by <c>chat-cancelled</c>.</summary>
    public static string CancelSend(long chatId, string clientId) =>
        ClientFrames.Json("cancel-send", new JsonObject { ["chatId"] = chatId, ["clientId"] = clientId });
}
