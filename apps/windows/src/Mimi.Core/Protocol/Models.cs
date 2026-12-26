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

/// <param name="Id">With <paramref name="Input"/>, <paramref name="Ok"/> and <paramref name="Output"/>, sent for Code sessions only.</param>
/// <param name="Ok">Null while there is no result.</param>
public sealed record ToolSummary(string Name, string Summary = "", string Id = "", bool? Ok = null, string Output = "", JsonElement Input = default);

public sealed record QuotedMessage(long Id, string Role, string Agent = "", string Text = "");

public sealed record ApprovalView(long Id, string Status, string Workflow = "", string ExpiresAt = "", string? Note = null);

/// <summary>Who a forwarded message came from: the writer, and the chat it was in.</summary>
public sealed record ForwardedFrom(string From, string Chat = "");

/// <summary>
/// A component shown with a message (packages/shared/src/cards.ts): plain data that the app draws from its own catalog
/// by <c>Type</c>. A type this app does not know, or data of the wrong shape, is drawn from <c>Fallback</c> (markdown).
/// </summary>
public sealed record CardView(string Type = "", string Fallback = "", JsonElement Data = default);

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
    IReadOnlyList<string>? Reactions = null,
    IReadOnlyList<CardView>? Cards = null,
    string? TraceId = null)
{
    public IReadOnlyList<CardView> CardList => Cards ?? [];
    public IReadOnlyList<AttachmentView> Files => Attachments ?? [];
    public IReadOnlyList<ToolSummary> ToolList => Tools ?? [];
    public IReadOnlyList<string> ReactionList => Reactions ?? [];
}

/// <summary>A pinned message, as the pin bar lists it (protocol.ts PinView).</summary>
public sealed record PinView(long Id, long SessionId, string Role, string Agent = "", string Text = "", string CreatedAt = "");

/// <summary>One model call from the usage log (the "which model answered" audit; protocol.ts ModelUsageView).</summary>
public sealed record ModelUsageView(
    long Id,
    string CreatedAt,
    string Agent,
    string Provider,
    string Model,
    long InputTokens,
    long OutputTokens,
    double CostUsd,
    bool CostUnknown = false,
    bool CostUncertain = false,
    /// <summary>success | fail | reject | cancel; null on rows recorded before outcome tracking.</summary>
    string? Outcome = null,
    /// <summary>HTTP status from the provider; null = never fired / stopped / unknown (old rows).</summary>
    long? HttpStatus = null,
    long? DurationMs = null,
    /// <summary>Milliseconds to first streamed token; null for embedding/non-streaming/old rows.</summary>
    long? TtftMs = null,
    long? ReasoningTokens = null,
    long? CacheReadTokens = null,
    long? CacheWriteTokens = null,
    string? RequestId = null,
    string? StopReason = null,
    string? Endpoint = null,
    string? Method = null,
    bool? Streaming = null,
    string? Protocol = null,
    string? Product = null,
    string? SessionId = null,
    string? UserAgent = null,
    string? Location = null,
    /// <summary>Allowlisted request headers only (accept, content-type, user-agent, x-opencode-session).</summary>
    IReadOnlyDictionary<string, string>? Headers = null);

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
    long? ParentId = null,
    /// <summary>True when this is a side session: a room nested in a direct chat, opened for one activity.</summary>
    bool Side = false,
    /// <summary>How many times a side session was finished and reported back (0 = never).</summary>
    long FinishRound = 0);

/// <summary>A coding session of the Workspace window (protocol.ts CodeSessionView). Not a chat.</summary>
public sealed record CodeSessionView(
    long Id,
    string Title = "",
    string Folder = "",
    string Mode = "build",
    string Model = "",
    string Effort = "",
    bool Pinned = false,
    bool Archived = false,
    long? ParentId = null,
    bool Unread = false,
    string CreatedAt = "",
    string LastMessageAt = "",
    /// <summary>A turn of the session is running now.</summary>
    bool Running = false,
    /// <summary>The agent waits for the user to answer a permission question.</summary>
    bool Waiting = false,
    /// <summary>The user's own section of the list; empty = under its project folder.</summary>
    string Section = "",
    /// <summary>The file its messages are mirrored to, on the computer the core runs on.</summary>
    string LogFile = "",
    /// <summary>Folders it works in besides <paramref name="Folder"/>; null from a core that has none.</summary>
    IReadOnlyList<string>? ExtraFolders = null)
{
    public IReadOnlyList<string> ExtraFolderList => ExtraFolders ?? [];
}

/// <summary>A message waiting for a coding session's turn to end; <paramref name="Paused"/> ones wait to be told to go on.</summary>
public sealed record CodeQueuedView(long Id, string Text = "", bool Paused = false, string? ClientId = null);

/// <summary>An unattended coding job (protocol.ts CodeJobView): code, check, review, fix, until the checks pass.</summary>
public sealed record CodeJobView(
    string Id,
    string Title = "",
    string Folder = "",
    /// <summary>waiting (for the question on the PC's screen) | running | paused | done | stopped</summary>
    string State = "",
    /// <summary>code | check | review</summary>
    string Phase = "",
    /// <summary>Why it paused.</summary>
    string Reason = "",
    int Round = 1,
    long Tokens = 0,
    long MaxTokens = 0,
    double CostUsd = 0,
    double MaxUsd = 0,
    long CodeId = 0)
{
    /// <summary>Not over: it can still be stopped.</summary>
    public bool IsOpen => State is "waiting" or "running" or "paused";

    /// <summary>What "go on" adds to a job that stopped on its cap: half again of what was approved.</summary>
    public (long Tokens, double Usd) More => Reason == "budget" ? (MaxTokens / 2, Math.Round(MaxUsd / 2, 2)) : (0, 0);
}

/// <summary>A plan file a coding session saved (protocol.ts CodePlanView).</summary>
public sealed record CodePlanView(string File, string Title = "", string CreatedAt = "", string UpdatedAt = "");

/// <summary>What a coding session's model calls have used so far (protocol.ts CodeUsageView).</summary>
public sealed record CodeUsageView(
    long Tokens = 0,
    double CostUsd = 0,
    /// <summary>Input / output / cached tokens behind <paramref name="Tokens"/>; older cores send none.</summary>
    long InputTokens = 0,
    long OutputTokens = 0,
    long CachedTokens = 0,
    /// <summary>The prompt size of the last call (the context now) and the model's window; 0 = unknown.</summary>
    long ContextTokens = 0,
    long WindowTokens = 0,
    /// <summary>The size the user chose to compact at (0 = automatic).</summary>
    long CompactAtTokens = 0,
    /// <summary>Tokens of the whole session tree: this session and the sessions forked from it.</summary>
    long TreeTokens = 0,
    /// <summary>One entry per model call, oldest first: the graph draws these.</summary>
    IReadOnlyList<CodeUsageStepView>? Steps = null,
    /// <summary>What fills the context now, for the breakdown cards; null from an older core.</summary>
    CodeContextView? Context = null,
    /// <summary>Calls of this session whose price nobody knows (their cost is left out of <paramref name="CostUsd"/>).</summary>
    int? UnknownCalls = null,
    /// <summary>The tree's cost and its calls without a price, like <paramref name="TreeTokens"/>; null from an older core.</summary>
    double? TreeCostUsd = null,
    int? TreeUnknownCalls = null,
    /// <summary>The newest turn only; null before the first message or from an older core.</summary>
    CodeTurnView? Turn = null)
{
    public IReadOnlyList<CodeUsageStepView> StepList => Steps ?? [];
}

/// <summary>
/// The newest turn of a session: everything logged at or after its newest user message
/// (<paramref name="StartedAt"/> is that message's time).
/// </summary>
public sealed record CodeTurnView(
    string StartedAt = "",
    long Tokens = 0,
    int Edits = 0,
    int Errors = 0,
    double CostUsd = 0,
    int UnknownCalls = 0);

/// <summary>
/// What fills a coding session's context, as the Usage tab breaks it down (protocol.ts CodeContextView).
/// Every list is an estimate made by the core; only the provider's own total is exact.
/// </summary>
public sealed record CodeContextView(
    int MessageCount = 0,
    IReadOnlyList<CodeContextRow>? Zones = null,
    IReadOnlyList<CodeContextRow>? Parts = null,
    IReadOnlyList<CodeContextServer>? Mcp = null,
    IReadOnlyList<CodeContextSkill>? Skills = null,
    IReadOnlyList<string>? Memory = null)
{
    public IReadOnlyList<CodeContextRow> ZoneList => Zones ?? [];
    public IReadOnlyList<CodeContextRow> PartList => Parts ?? [];
    public IReadOnlyList<CodeContextServer> McpList => Mcp ?? [];
    public IReadOnlyList<CodeContextSkill> SkillList => Skills ?? [];
    public IReadOnlyList<string> MemoryList => Memory ?? [];

    /// <summary>The tokens of one part (or 0), by its key.</summary>
    public long Part(string key) => PartList.FirstOrDefault(part => part.Key == key)?.Tokens ?? 0;
}

/// <summary>One slice of the context: a zone (file, thinking, …) or a part (system, messages, …) and its tokens.</summary>
public sealed record CodeContextRow(string Key = "", long Tokens = 0);

/// <summary>An MCP server offering tools (or called) in the session.</summary>
public sealed record CodeContextServer(string Name = "", int Tools = 0, long Tokens = 0, int Calls = 0);

/// <summary>A skill in the agent's list or loaded in the session.</summary>
public sealed record CodeContextSkill(string Name = "", long Tokens = 0, int Calls = 0);

/// <summary>One model call of a coding session, for the usage graph (protocol.ts CodeUsageStepView).</summary>
public sealed record CodeUsageStepView(string At = "", long ContextTokens = 0, long OutputTokens = 0, double CostUsd = 0);

/// <summary>A command the agent of a coding session started in the background (protocol.ts CodeTaskView).</summary>
public sealed record CodeTaskView(long Pid, bool Running = false, long? ExitCode = null, string StartedAt = "", string Cwd = "", string Command = "");

/// <summary>One piece of the text a model was given (protocol.ts RawContextBlock); secrets were taken out by the core.</summary>
public sealed record RawContextBlock(string Kind = "", string? Name = null, string Text = "", long Tokens = 0, long? CutChars = null);

/// <summary>
/// The text of a session's context (protocol.ts RawContextView): "sent" is the newest model call as it went out,
/// "rebuilt" is put together from what is stored.
/// </summary>
public sealed record RawContextView(string Source = "", string? At = null, string Model = "", IReadOnlyList<RawContextBlock>? Blocks = null)
{
    public IReadOnlyList<RawContextBlock> BlockList => Blocks ?? [];

    /// <summary>All of it as one text, for the clipboard; every block starts with a line that says what it is.</summary>
    public string AsText() => string.Join("\n\n", BlockList.Select(block =>
        $"===== {block.Kind}{(block.Name is null ? "" : $" {block.Name}")} =====\n{block.Text}"));
}

/// <summary>One tool call of a coding session's agent (protocol.ts CodeActivityView).</summary>
public sealed record CodeActivityView(string At, string Tool, string Risk = "", bool Ok = true, long DurationMs = 0, string? Error = null, string? Input = null);

/// <summary>A line of the activity that is not a tool call: a question and its answer, or a change of mode (protocol.ts CodeEventView).</summary>
public sealed record CodeEventView(string At, string Kind, string Summary = "", string? Detail = null);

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
    long? ChatId = null,
    /// <summary>The Code session it belongs to, added the same way.</summary>
    long? CodeId = null);

/// <summary>One answer an agent offers (protocol: <c>ask_user</c>).</summary>
public sealed record QuestionOption(string Label, string? Description = null);

public sealed record UserQuestion(string Header, string Question, IReadOnlyList<QuestionOption>? Options = null, bool MultiSelect = false)
{
    public IReadOnlyList<QuestionOption> OptionList => Options ?? [];
}

/// <summary>Questions an agent waits on (events.ts QuestionRequest). One of <see cref="ChatId"/> and <see cref="CodeId"/> is set when listed.</summary>
public sealed record QuestionRequest(
    string Id,
    string Thread = "",
    string Agent = "",
    IReadOnlyList<UserQuestion>? Questions = null,
    long? ChatId = null,
    long? CodeId = null)
{
    public IReadOnlyList<UserQuestion> QuestionList => Questions ?? [];
}

public sealed record QuestionAnswer(IReadOnlyList<string> Picked, string? Other = null);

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

/// <summary>
/// A sign-in the PC agent opened a visible browser window for and the user must finish themselves
/// (protocol.ts PcLoginView). The password is typed in that window only — never in the chat, never in a
/// tool — so the card takes just "finished" / "cancel" and has no input field. Shown in every chat.
/// </summary>
public sealed record PcLoginView(
    string Id,
    string Url = "",
    string Reason = "",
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
    IReadOnlyList<PermissionRequest>? PendingPermissions = null,
    IReadOnlyList<CardView>? Cards = null,
    IReadOnlyList<QuestionRequest>? PendingQuestions = null,
    /// <summary>The model is thinking right now (the snapshot of the core); the start time is <c>ThinkingSince</c>.</summary>
    bool Thinking = false,
    /// <summary>When that thinking began (UTC ISO), so the seconds count from the same moment.</summary>
    string? ThinkingSince = null,
    /// <summary>The tool whose arguments the model is writing right now.</summary>
    string? WritingTool = null);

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
