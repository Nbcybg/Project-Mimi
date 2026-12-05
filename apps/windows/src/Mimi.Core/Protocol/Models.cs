using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mimi.Core.Protocol;

/// <summary>The client API this app is built against (docs/native/api-versioning.md).</summary>
public static class ClientApi
{
    public const int Version = 1;

    /// <summary>
    /// The oldest core API this app works with. API 0 cores (before Phase 1) still chat, but lack
    /// <c>chat-turn-messages</c>, Range on files and push; the app copes (it reopens the chat after a turn).
    /// </summary>
    public const int MinSupportedCoreApi = 0;
}

/// <summary>Close codes of <c>/ws</c> (docs/native/realtime.md 7.4).</summary>
public static class CloseCodes
{
    public const int HelloTimeout = 4001;
    public const int InvalidToken = 4003;
    public const int RateLimited = 4029;
    public const int ClientTooOld = 4426;
    public const int GatewayCoreRefused = 4502;
}

/// <summary>One JSON setup for the whole app: newer cores add fields, so unknown ones are skipped.</summary>
public static class MimiJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static T? Decode<T>(JsonElement element)
    {
        try
        {
            return element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? default : element.Deserialize<T>(Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);
}

public sealed record Health(bool Ok = false, string Version = "", int Api = 0, int MinClientApi = 0, bool Accounts = false, string License = "", string Source = "")
{
    /// <summary>Where the server says its source is (AGPL section 13); only a web address becomes a link.</summary>
    public Uri? SourceLink => Uri.TryCreate(Source, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;
}

public sealed record LoginRequest(string Username, string Password, string? Code = null);

public sealed record LoginResponse(string Token, string Username = "", string ExpiresAt = "", string WebhookBase = "");

public sealed record ErrorBody(string Error = "", bool TwoFactor = false);

public sealed record SpeechStyle(string? Emotion = null, string? Tone = null, string? Voice = null, double? Speed = null);

public sealed record AttachmentView(
    string Id,
    string Kind,
    string Name,
    string Mime,
    long Size = 0,
    string Text = "",
    string Caption = "",
    string? DeletedAt = null)
{
    public bool IsImage => Kind == "image" && DeletedAt is null;
}

public sealed record ToolSummary(string Name, string Summary = "");

public sealed record QuotedMessage(long Id, string Role, string Agent = "", string Text = "");

public sealed record ApprovalView(long Id, string Status, string Workflow = "", string ExpiresAt = "", string? Note = null);

/// <summary>Who a forwarded message came from: the writer, and the chat it was in.</summary>
public sealed record ForwardedFrom(string From, string Chat = "");

public sealed record ChatMessageView(
    long Id,
    string Role,
    string Agent = "",
    string Text = "",
    SpeechStyle? Speech = null,
    string CreatedAt = "",
    IReadOnlyList<AttachmentView>? Attachments = null,
    IReadOnlyList<ToolSummary>? Tools = null,
    QuotedMessage? ReplyTo = null,
    string? ClientId = null,
    ApprovalView? Approval = null,
    bool Pinned = false,
    ForwardedFrom? ForwardedFrom = null,
    IReadOnlyList<string>? Reactions = null)
{
    public IReadOnlyList<AttachmentView> Files => Attachments ?? [];
    public IReadOnlyList<ToolSummary> ToolList => Tools ?? [];
    public IReadOnlyList<string> ReactionList => Reactions ?? [];
}

/// <summary>A pinned message, as the pin bar lists it (protocol.ts PinView).</summary>
public sealed record PinView(long Id, long SessionId, string Role, string Agent = "", string Text = "", string CreatedAt = "");

/// <summary>One model call from the usage log (the "which model answered" audit).</summary>
public sealed record ModelUsageView(
    long Id,
    string CreatedAt,
    string Agent,
    string Provider,
    string Model,
    long InputTokens,
    long OutputTokens,
    double CostUsd);

/// <summary>One message found by <c>search</c>.</summary>
public sealed record SearchHit(
    long MessageId,
    long ChatId,
    long SessionId,
    string ChatTitle = "",
    string SessionTitle = "",
    string Role = "",
    string Agent = "",
    string Snippet = "",
    string CreatedAt = "");

public sealed record ChatView(
    long Id,
    string Kind,
    string Title = "",
    IReadOnlyList<string>? Agents = null,
    string? LastMessageAt = null,
    string Preview = "",
    bool Unread = false)
{
    public IReadOnlyList<string> AgentNames => Agents ?? [];
}

public sealed record SessionView(
    long Id,
    long ChatId,
    string Title = "",
    string Summary = "",
    bool Auto = true,
    string CreatedAt = "",
    string LastMessageAt = "",
    string? ReadAt = null,
    bool Unread = false,
    bool Pinned = false,
    bool Archived = false,
    bool IsChapter = false,
    long? ParentId = null);

public sealed record PermissionRequest(
    string Id,
    string Tool,
    string TraceId = "",
    string Agent = "",
    string Risk = "",
    JsonElement Input = default,
    string Summary = "",
    long TimeoutMs = 0,
    bool NoGrant = false,
    string CreatedAt = "",
    /// <summary>The chat it belongs to; the core adds it when it lists the questions still open on connect.</summary>
    long? ChatId = null);

/// <summary>
/// A question the PC agent put on the computer's own screen and still waits on (protocol.ts PcConsentView). Only someone
/// at that screen can answer it; the app shows it in every chat so nobody wonders why the PC is quiet.
/// </summary>
public sealed record PcConsentView(
    string Id,
    string Tool = "",
    string Risk = "",
    string Summary = "",
    string Agent = "",
    long? ChatId = null,
    long? SessionId = null,
    string? PcName = null,
    string AskedAt = "",
    string ExpiresAt = "");

public sealed record LiveTool(string Id, string Name, string Arg = "", string? Risk = null, bool? Ok = null, string Output = "");

public sealed record LiveTurnView(
    long SessionId,
    string Agent,
    string Model = "",
    string Text = "",
    SpeechStyle? Speech = null,
    IReadOnlyList<LiveTool>? Tools = null,
    IReadOnlyList<AttachmentView>? Attachments = null,
    IReadOnlyList<PermissionRequest>? PendingPermissions = null);

public sealed record AgentSummary(string Name, string? DisplayName = null, string Description = "");

/// <summary>The fields of an agent the chat screens use (the editor's are many more).</summary>
public sealed record AgentView(string Name, string? DisplayName = null, string Description = "", string? Avatar = null, string? Portrait = null, string WorkingFolder = "",
    /// <summary>สกิลที่ agent นี้มี — ใช้เติมรายการ "/ชื่อสกิล" ในช่องพิมพ์</summary>
    IReadOnlyList<string>? Skills = null)
{
    public string ShownName => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName!;
}

/// <summary><c>GET /api/push/info</c>: the push services that work and the Entra ID app id a WNS channel is made for.</summary>
public sealed record PushInfo(IReadOnlyList<string>? Platforms = null, string? WnsRemoteId = null)
{
    public bool Wns => (Platforms ?? []).Contains("wns") && Guid.TryParse(WnsRemoteId, out _);
}

public sealed record NotificationSyncItem(long Id, string Kind, string Title = "", string Body = "", long? ChatId = null, string CreatedAt = "", bool Read = false);

public sealed record WidgetChat(long Id, string Title = "", string Agent = "", string? Avatar = null, string Preview = "", string? LastMessageAt = null, int Unread = 0);

public sealed record WidgetView(IReadOnlyList<WidgetChat>? Chats = null, long? BusyChat = null);
