using System.Net.WebSockets;
using System.Text.Json;
using Mimi.Core.Net;

namespace Mimi.Core.Tests;

/// <summary>The API 3 hello (realtime.md §9.1) and the deflate fallback rule (§9.7).</summary>
public class ClientHelloTests
{
    [Fact]
    public void The_hello_declares_api_3_and_only_the_caps_this_app_handles()
    {
        using var hello = JsonDocument.Parse(ClientHello.Frame("t", "1.2.3"));
        var root = hello.RootElement;
        Assert.Equal("hello", root.GetProperty("type").GetString());
        Assert.Equal("t", root.GetProperty("token").GetString());
        var client = root.GetProperty("client");
        Assert.Equal("windows", client.GetProperty("platform").GetString());
        Assert.Equal("1.2.3", client.GetProperty("version").GetString());
        Assert.Equal(3, client.GetProperty("api").GetInt32());
        var caps = client.GetProperty("caps").EnumerateArray().Select(cap => cap.GetString()).ToList();
        Assert.Equal(["chat-delta", "welcome-lite", "upload-resume", "image-width", "thinking", "send-first"], caps);
        // Permission questions of other chats reach the attention board only without chat-subscribe.
        Assert.DoesNotContain("chat-subscribe", caps);
        Assert.DoesNotContain("notify-only", caps);
    }

    [Fact]
    public async Task The_socket_sends_the_api_3_hello()
    {
        var fake = new FakeSocket();
        using var socket = new MimiSocket(() => fake, () => ("http://localhost:8787", "t"), "1.0");
        socket.Start();
        await Wait.Until(() =>
        {
            lock (fake.Sent) return fake.Sent.Count > 0;
        });
        lock (fake.Sent) Assert.Contains("\"caps\":[\"chat-delta\"", fake.Sent[0]);
    }

    [Theory]
    [InlineData(null, 1002, true)]
    [InlineData("The WebSocket received a frame with one or more reserved bits set.", null, true)]
    [InlineData("The remote party closed the WebSocket connection without completing the close handshake.", 1006, false)]
    [InlineData(null, 1000, false)]
    public void Only_an_unagreed_compressed_frame_turns_deflate_off(string? message, int? close, bool breaks)
    {
        var error = message is null ? null : new WebSocketException(message);
        Assert.Equal(breaks, ClientWebSocketConnection.IsDeflateBreak(error, close));
    }
}
