using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mimi.Core.Protocol;

/// <summary>What a tool, a sub-agent or the model did during a turn (packages/shared/src/events.ts).</summary>
public abstract record AgentEvent
{
    public sealed record RunStart(string Agent, string Model) : AgentEvent;
    public sealed record TextDelta(string Text) : AgentEvent;
    /// <summary>The model's thinking, as it comes (only a client that declared `thinking` gets it).</summary>
    public sealed record ReasoningDelta(string Text) : AgentEvent;
    /// <summary>The model began writing a tool call: its name only, never its arguments.</summary>
    public sealed record ToolInputStart(string Id, string Name) : AgentEvent;
    public sealed record ToolCall(string Id, string Name, JsonElement Input, string? Risk) : AgentEvent;
    public sealed record ToolResult(string CallId, bool Ok, string Output) : AgentEvent;
    public sealed record Attachment(AttachmentView File) : AgentEvent;
    /// <summary>A component the agent shows under its message (a product comparison).</summary>
    public sealed record Card(CardView View) : AgentEvent;
    public sealed record Permission(PermissionRequest Request) : AgentEvent;
    public sealed record PermissionDecision(string RequestId) : AgentEvent;
    /// <summary>The agent asks the user and waits (<c>ask_user</c>).</summary>
    public sealed record Question(QuestionRequest Request) : AgentEvent;
    /// <summary>The model changed after a limit or failure; shown in the room with its reason.</summary>
    public sealed record ModelSwitch(string From, string To, string Reason, string Code, long? ResetAt) : AgentEvent;
    public sealed record Activity(string Agent, AgentEvent Event) : AgentEvent;
    /// <summary>A peer objected to its work: the board pauses it and only the user may decide.</summary>
    public sealed record TeamObjection(long TaskId, string By, string To, string Reason, string Evidence) : AgentEvent;
    public sealed record RunFinish(string Reason, string Text, SpeechStyle? Speech, string? Error, string? ErrorCode, string? HandoffTo, int Rounds = 0, TurnUsage? Usage = null) : AgentEvent;
    /// <summary>A task card event (task-start / -update / -step / -plan / -receipt / -finish), kept as JSON.</summary>
    public sealed record Task(string Type, JsonElement Json) : AgentEvent;
    /// <summary>Usage, task cards and anything newer: not shown by this version of the app.</summary>
    public sealed record Other(string Type) : AgentEvent;
}

/// <summary>What one turn used (<c>run-finish.usage</c>).</summary>
public sealed record TurnUsage(long InputTokens = 0, long OutputTokens = 0, long CachedTokens = 0, double CostUsd = 0);

/// <summary>Frames the core sends (protocol.ts ServerMessage); only the ones this app uses are typed.</summary>
public abstract record ServerFrame
{
    public sealed record Welcome(
        IReadOnlyList<AgentSummary> AgentSummaries,
        string DefaultAgent,
        IReadOnlyList<long> BusyChats,
        IReadOnlyList<PermissionRequest> PendingPermissions,
        string? Version,
        int Api,
        int MinClientApi,
        IReadOnlyList<PcConsentView>? PcConsents = null,
        /// <summary>Sign-in windows still waiting for the user on the PC (WP5 5e).</summary>
        IReadOnlyList<PcLoginView>? PcLogins = null,
        /// <summary>The core honours a model chosen for one chat (<c>mimi.chat.&lt;id&gt;.model</c>).</summary>
        bool ChatModel = false,
        IReadOnlyList<QuestionRequest>? PendingQuestions = null) : ServerFrame;
    public sealed record Pong : ServerFrame;
    public sealed record Chats(IReadOnlyList<ChatView> List) : ServerFrame;
    public sealed record Agents(IReadOnlyList<AgentView> List, string? DefaultAgent) : ServerFrame;
    public sealed record ChatHistory(
        ChatView Chat,
        SessionView? Session,
        IReadOnlyList<SessionView> Sessions,
        IReadOnlyList<ChatMessageView> Messages,
        bool HasMore,
        long? BeforeId,
        long? AfterId,
        LiveTurnView? Live,
        IReadOnlyList<PinView>? Pins = null,
        /// <summary>The chat's current main session, when the core has side sessions; absent on an older core.</summary>
        long? DefaultSessionId = null) : ServerFrame;
    public sealed record ChatSession(long ChatId, SessionView Session, bool Started) : ServerFrame;
    /// <summary>The chat's session list changed (a side room opened or finished, another room changed):
    /// update the list and the flags of the room on screen, never switch rooms for it.</summary>
    public sealed record ChatSessions(long ChatId, IReadOnlyList<SessionView> Sessions, long? DefaultSessionId = null) : ServerFrame;
    /// <summary>Every coding session (archived ones too), sent whenever one changes.</summary>
    public sealed record CodeSessions(IReadOnlyList<CodeSessionView> List) : ServerFrame;
    /// <summary>The unattended coding jobs, sent whenever one changes.</summary>
    public sealed record CodeJobs(IReadOnlyList<CodeJobView> List) : ServerFrame;
    /// <summary>The reply to <c>code-session-create</c>: the session that was made.</summary>
    public sealed record CodeSession(CodeSessionView Session) : ServerFrame;
    /// <summary>The reply to <c>code-open</c>: a page of the session's messages, oldest first.</summary>
    public sealed record CodeHistory(long Id, CodeSessionView Session, IReadOnlyList<ChatMessageView> Messages, bool HasMore, long? BeforeId, IReadOnlyList<QuestionRequest>? PendingQuestions = null, IReadOnlyList<PermissionRequest>? PendingPermissions = null) : ServerFrame;
    public sealed record CodeMessage(long Id, ChatMessageView Message) : ServerFrame;
    public sealed record CodeEvent(long Id, string Agent, AgentEvent Event) : ServerFrame;
    public sealed record CodeTurnMessages(long Id, long AfterId, IReadOnlyList<ChatMessageView> Messages) : ServerFrame;
    public sealed record CodePlans(long Id, string Folder, IReadOnlyList<CodePlanView> Plans) : ServerFrame;
    public sealed record CodeQueue(long Id, IReadOnlyList<CodeQueuedView> Items) : ServerFrame;
    public sealed record CodePlan(long Id, string File, string Markdown) : ServerFrame;
    public sealed record CodeActivity(long Id, IReadOnlyList<CodeActivityView> Items, CodeUsageView Usage, IReadOnlyList<CodeEventView> Events) : ServerFrame;
    public sealed record CodeContext(long Id, RawContextView Context) : ServerFrame;
    public sealed record CodeTasks(long Id, IReadOnlyList<CodeTaskView> Items) : ServerFrame;
    public sealed record CodeTaskOutput(long Id, long Pid, string Text) : ServerFrame;
    public sealed record ChatMessage(long ChatId, long SessionId, ChatMessageView Message) : ServerFrame;
    public sealed record ChatEvent(long ChatId, long SessionId, string Agent, AgentEvent Event) : ServerFrame;
    public sealed record ChatTurnMessages(long ChatId, long SessionId, long AfterId, IReadOnlyList<ChatMessageView> Messages) : ServerFrame;
    public sealed record Busy(long? ChatId, bool Done) : ServerFrame;
    public sealed record Transcribing(long ChatId, bool On) : ServerFrame;
    public sealed record Viewing(long ChatId, bool On) : ServerFrame;
    public sealed record ChatChanged(long ChatId, long SessionId) : ServerFrame;
    public sealed record PermissionResolved(string RequestId) : ServerFrame;
    /// <summary>A question was answered, closed or given up: its card goes away on every device.</summary>
    public sealed record QuestionResolved(string RequestId) : ServerFrame;
    public sealed record Notification(string Kind, string Title, string Body, long? ChatId, long? Id) : ServerFrame;
    /// <summary>An event of background work outside any chat (it may ask for permission).</summary>
    public sealed record Background(AgentEvent Event) : ServerFrame;
    public sealed record Error(string Message, string? Code, long? ChatId, string? ClientId, string? RequestType, long? CodeId = null) : ServerFrame;
    public sealed record SecurityAlert(string At) : ServerFrame;
    public sealed record PcStatus(bool Online, string? Name) : ServerFrame;
    /// <summary>The PC agent waits for someone to answer a question at its own screen (shown in every chat).</summary>
    public sealed record PcConsent(PcConsentView Request) : ServerFrame;
    /// <summary>That question ended: <paramref name="Outcome"/> is allowed, denied, timeout (nobody answered) or gone (the PC agent left).</summary>
    public sealed record PcConsentDone(string Id, string Outcome) : ServerFrame;
    /// <summary>A sign-in window the PC agent opened and the user must finish themselves (shown in every chat; answered from any device).</summary>
    public sealed record PcLogin(PcLoginView Request) : ServerFrame;
    /// <summary>That sign-in wait ended: done, cancel, timeout (nobody finished) or gone (the wait was dropped).</summary>
    public sealed record PcLoginDone(string Id, string Outcome) : ServerFrame;
    /// <summary>How full a session is (the header meter): tokens sent, the window, cache share, cost.</summary>
    public sealed record SessionContext(long ChatId, long SessionId, long UsedTokens, long WindowTokens, double? CacheHitPct, double CostUsd, long ConversationTokens, long MaxTokens, JsonElement? Detail = null) : ServerFrame;
    /// <summary>Screen settings shared by the user's devices that changed (null = removed).</summary>
    public sealed record Ui(IReadOnlyDictionary<string, string?> Values) : ServerFrame;
    /// <summary>A message was pinned or unpinned, or its reactions changed; <see cref="Pins"/> is the chat's whole pin list.</summary>
    public sealed record MessageMarks(long ChatId, long SessionId, long MessageId, bool Pinned, IReadOnlyList<string> Reactions, IReadOnlyList<PinView> Pins) : ServerFrame;
    /// <summary>The answer to <c>rewind</c>: the text taken back, to edit and send again, and the files put back.</summary>
    public sealed record Rewound(long ChatId, long SessionId, string Text, IReadOnlyList<string> Restored, IReadOnlyList<string> Skipped) : ServerFrame;
    public sealed record SearchResults(string Query, IReadOnlyList<SearchHit> Hits) : ServerFrame;
    /// <summary>The answer to <c>model-usage</c>: which models actually answered, newest first.</summary>
    public sealed record ModelUsage(IReadOnlyList<ModelUsageView> Rows) : ServerFrame;
    /// <summary>The notification inbox (the newest first) and how many are unread.</summary>
    public sealed record Notifications(IReadOnlyList<NotificationSyncItem> Items, int Unread) : ServerFrame;
    public sealed record Unknown(string Type) : ServerFrame;
}

/// <summary>Parses the text frames of <c>/ws</c>. Never throws: a broken frame is <see cref="ServerFrame.Unknown"/>.</summary>
public static class FrameParser
{
    private static string? Str(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Long(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static bool Bool(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static JsonElement Get(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) ? value : default;

    private static T? Decode<T>(JsonElement json, string key) => MimiJson.Decode<T>(Get(json, key));

    private static IReadOnlyList<T> List<T>(JsonElement json, string key) => Decode<List<T>>(json, key) ?? [];

    private static T Required<T>(T? value, string what) where T : class =>
        value ?? throw new FormatException($"missing {what}");

    private static long Required(long? value, string what) => value ?? throw new FormatException($"missing {what}");

    public static AgentEvent ParseEvent(JsonElement json)
    {
        var type = Str(json, "type") ?? "";
        switch (type)
        {
            case "run-start":
                return new AgentEvent.RunStart(Str(json, "agent") ?? "", Str(json, "model") ?? "");
            case "text-delta":
                return new AgentEvent.TextDelta(Str(json, "text") ?? "");
            case "reasoning-delta":
                return new AgentEvent.ReasoningDelta(Str(json, "text") ?? "");
            case "tool-input-start":
                return new AgentEvent.ToolInputStart(Str(json, "id") ?? "", Str(json, "name") ?? "");
            case "tool-call":
            {
                var call = Get(json, "call");
                return call.ValueKind == JsonValueKind.Object
                    ? new AgentEvent.ToolCall(Str(call, "id") ?? "", Str(call, "name") ?? "", Get(call, "input").Clone(), Str(json, "risk"))
                    : new AgentEvent.Other(type);
            }
            case "tool-result":
            {
                var result = Get(json, "result");
                return result.ValueKind == JsonValueKind.Object
                    ? new AgentEvent.ToolResult(Str(result, "callId") ?? "", Bool(result, "ok"), Str(result, "output") ?? "")
                    : new AgentEvent.Other(type);
            }
            case "attachment":
                return Decode<AttachmentView>(json, "attachment") is { } file ? new AgentEvent.Attachment(file) : new AgentEvent.Other(type);
            case "card":
                return Decode<CardView>(json, "card") is { Type.Length: > 0 } card ? new AgentEvent.Card(card) : new AgentEvent.Other(type);
            case "permission-request":
                return Decode<PermissionRequest>(json, "request") is { } request ? new AgentEvent.Permission(request) : new AgentEvent.Other(type);
            case "question-request":
                return Decode<QuestionRequest>(json, "request") is { QuestionList.Count: > 0 } asked ? new AgentEvent.Question(asked) : new AgentEvent.Other(type);
            case "permission-decision":
                return new AgentEvent.PermissionDecision(Str(json, "requestId") ?? "");
            case "model-switch":
                return new AgentEvent.ModelSwitch(
                    Str(json, "from") ?? "",
                    Str(json, "to") ?? "",
                    Str(json, "reason") ?? "",
                    Str(json, "code") ?? "",
                    Long(json, "resetAt"));
            case "agent-activity":
            {
                var inner = Get(json, "event");
                return new AgentEvent.Activity(Str(json, "agent") ?? "", inner.ValueKind == JsonValueKind.Object ? ParseEvent(inner) : new AgentEvent.Other("?"));
            }
            case "team-objection":
                return new AgentEvent.TeamObjection(
                    Long(json, "taskId") ?? 0,
                    Str(json, "by") ?? "",
                    Str(json, "to") ?? "",
                    Str(json, "reason") ?? "",
                    Str(json, "evidence") ?? "");
            case "run-finish":
            {
                var handoff = Get(json, "handoff");
                return new AgentEvent.RunFinish(
                    Str(json, "reason") ?? "",
                    Str(json, "text") ?? "",
                    Decode<SpeechStyle>(json, "speech"),
                    Str(json, "error"),
                    Str(json, "errorCode"),
                    handoff.ValueKind == JsonValueKind.Object ? Str(handoff, "to") : null,
                    (int)(Long(json, "rounds") ?? 0),
                    Decode<TurnUsage>(json, "usage"));
            }
            case "task-start" or "task-update" or "task-step" or "task-plan" or "task-receipt" or "task-finish":
                return new AgentEvent.Task(type, json.Clone());
            default:
                return new AgentEvent.Other(type);
        }
    }

    public static ServerFrame Parse(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return new ServerFrame.Unknown("");
        }
        using (document)
        {
            var json = document.RootElement;
            if (json.ValueKind != JsonValueKind.Object) return new ServerFrame.Unknown("");
            var type = Str(json, "type") ?? "";
            try
            {
                return ParseKnown(json, type);
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
            {
                return new ServerFrame.Unknown(type);
            }
        }
    }

    private static ServerFrame ParseKnown(JsonElement json, string type) => type switch
    {
        "welcome" => new ServerFrame.Welcome(
            List<AgentSummary>(json, "agents"),
            Str(json, "defaultAgent") ?? "",
            List<long>(json, "busyChats"),
            List<PermissionRequest>(json, "pendingPermissions"),
            Str(json, "version"),
            (int)(Long(json, "api") ?? 0),
            (int)(Long(json, "minClientApi") ?? 0),
            List<PcConsentView>(json, "pcConsents"),
            List<PcLoginView>(json, "pcLogins"),
            Bool(json, "chatModel"),
            List<QuestionRequest>(json, "pendingQuestions")),
        "pong" => new ServerFrame.Pong(),
        "chats" => new ServerFrame.Chats(List<ChatView>(json, "chats")),
        "agents" => new ServerFrame.Agents(List<AgentView>(json, "agents"), Str(json, "defaultAgent")),
        "chat-history" => new ServerFrame.ChatHistory(
            Required(Decode<ChatView>(json, "chat"), "chat"),
            Decode<SessionView>(json, "session"),
            List<SessionView>(json, "sessions"),
            List<ChatMessageView>(json, "messages"),
            Bool(json, "hasMore"),
            Long(json, "beforeId"),
            Long(json, "afterId"),
            Decode<LiveTurnView>(json, "live"),
            List<PinView>(json, "pins"),
            Long(json, "defaultSessionId")),
        "code-sessions" => new ServerFrame.CodeSessions(List<CodeSessionView>(json, "sessions")),
        "code-jobs" => new ServerFrame.CodeJobs(List<CodeJobView>(json, "jobs")),
        "code-session" => new ServerFrame.CodeSession(Required(Decode<CodeSessionView>(json, "session"), "session")),
        "code-history" => new ServerFrame.CodeHistory(
            Required(Long(json, "id"), "id"),
            Required(Decode<CodeSessionView>(json, "session"), "session"),
            List<ChatMessageView>(json, "messages"),
            Bool(json, "hasMore"),
            Long(json, "beforeId"),
            List<QuestionRequest>(json, "pendingQuestions"),
            // Null (not empty) from a core that does not send it, so the cards on screen are left alone.
            Decode<List<PermissionRequest>>(json, "pendingPermissions")),
        "code-message" => new ServerFrame.CodeMessage(Required(Long(json, "id"), "id"), Required(Decode<ChatMessageView>(json, "message"), "message")),
        "code-event" => new ServerFrame.CodeEvent(
            Required(Long(json, "id"), "id"),
            Str(json, "agent") ?? "",
            Get(json, "event").ValueKind == JsonValueKind.Object ? ParseEvent(Get(json, "event")) : throw new FormatException("missing event")),
        "code-turn-messages" => new ServerFrame.CodeTurnMessages(Required(Long(json, "id"), "id"), Long(json, "afterId") ?? 0, List<ChatMessageView>(json, "messages")),
        "code-queue" => new ServerFrame.CodeQueue(Required(Long(json, "id"), "id"), List<CodeQueuedView>(json, "items")),
        "code-plans" => new ServerFrame.CodePlans(Required(Long(json, "id"), "id"), Str(json, "folder") ?? "", List<CodePlanView>(json, "plans")),
        "code-plan" => new ServerFrame.CodePlan(Required(Long(json, "id"), "id"), Str(json, "file") ?? "", Str(json, "markdown") ?? ""),
        "code-context" => new ServerFrame.CodeContext(Required(Long(json, "id"), "id"), Required(Decode<RawContextView>(json, "context"), "context")),
        "code-tasks" => new ServerFrame.CodeTasks(Required(Long(json, "id"), "id"), List<CodeTaskView>(json, "items")),
        "code-task-output" => new ServerFrame.CodeTaskOutput(Required(Long(json, "id"), "id"), Long(json, "pid") ?? 0, Str(json, "text") ?? ""),
        "code-activity" => new ServerFrame.CodeActivity(Required(Long(json, "id"), "id"), List<CodeActivityView>(json, "items"), Decode<CodeUsageView>(json, "usage") ?? new CodeUsageView(), List<CodeEventView>(json, "events")),
        "chat-session" => new ServerFrame.ChatSession(Required(Long(json, "chatId"), "chatId"), Required(Decode<SessionView>(json, "session"), "session"), Bool(json, "started")),
        "chat-sessions" => new ServerFrame.ChatSessions(Required(Long(json, "chatId"), "chatId"), List<SessionView>(json, "sessions"), Long(json, "defaultSessionId")),
        "chat-message" => new ServerFrame.ChatMessage(Required(Long(json, "chatId"), "chatId"), Long(json, "sessionId") ?? 0, Required(Decode<ChatMessageView>(json, "message"), "message")),
        "chat-event" => new ServerFrame.ChatEvent(
            Required(Long(json, "chatId"), "chatId"),
            Long(json, "sessionId") ?? 0,
            Str(json, "agent") ?? "",
            Get(json, "event").ValueKind == JsonValueKind.Object ? ParseEvent(Get(json, "event")) : throw new FormatException("missing event")),
        "chat-turn-messages" => new ServerFrame.ChatTurnMessages(
            Required(Long(json, "chatId"), "chatId"),
            Long(json, "sessionId") ?? 0,
            Long(json, "afterId") ?? 0,
            List<ChatMessageView>(json, "messages")),
        "busy" => new ServerFrame.Busy(Long(json, "chatId"), Bool(json, "done")),
        "chat-transcribing" => new ServerFrame.Transcribing(Required(Long(json, "chatId"), "chatId"), Bool(json, "on")),
        "chat-viewing" => new ServerFrame.Viewing(Required(Long(json, "chatId"), "chatId"), Bool(json, "on")),
        "chat-changed" => new ServerFrame.ChatChanged(Required(Long(json, "chatId"), "chatId"), Long(json, "sessionId") ?? 0),
        "permission-resolved" => new ServerFrame.PermissionResolved(Str(json, "requestId") ?? ""),
        "question-resolved" => new ServerFrame.QuestionResolved(Str(json, "requestId") ?? ""),
        "notification" => ParseNotification(Get(json, "notification")),
        "event" => Get(json, "event").ValueKind == JsonValueKind.Object ? new ServerFrame.Background(ParseEvent(Get(json, "event"))) : new ServerFrame.Unknown(type),
        "error" => new ServerFrame.Error(Str(json, "message") ?? "", Str(json, "code"), Long(json, "chatId"), Str(json, "clientId"), Str(json, "requestType"), Long(json, "codeId")),
        "security-alert" => new ServerFrame.SecurityAlert(Str(json, "at") ?? ""),
        "pc-status" => new ServerFrame.PcStatus(Bool(json, "online"), Str(json, "name")),
        "pc-consent" => Decode<PcConsentView>(json, "request") is { } waiting ? new ServerFrame.PcConsent(waiting) : new ServerFrame.Unknown(type),
        "pc-consent-done" => new ServerFrame.PcConsentDone(Str(json, "id") ?? "", Str(json, "outcome") ?? ""),
        "pc-login-request" => Decode<PcLoginView>(json, "request") is { } login ? new ServerFrame.PcLogin(login) : new ServerFrame.Unknown(type),
        "pc-login-done" => new ServerFrame.PcLoginDone(Str(json, "id") ?? "", Str(json, "outcome") ?? ""),
        "session-context" => ParseContext(json),
        "ui" => new ServerFrame.Ui(Decode<Dictionary<string, string?>>(json, "values") ?? []),
        "message-marks" => new ServerFrame.MessageMarks(
            Required(Long(json, "chatId"), "chatId"),
            Long(json, "sessionId") ?? 0,
            Required(Long(json, "messageId"), "messageId"),
            Bool(json, "pinned"),
            List<string>(json, "reactions"),
            List<PinView>(json, "pins")),
        "rewound" => new ServerFrame.Rewound(
            Required(Long(json, "chatId"), "chatId"),
            Long(json, "sessionId") ?? 0,
            Str(json, "text") ?? "",
            List<string>(json, "restored"),
            List<string>(json, "skipped")),
        "search-results" => new ServerFrame.SearchResults(Str(json, "query") ?? "", List<SearchHit>(json, "hits")),
        "model-usage" => new ServerFrame.ModelUsage(List<ModelUsageView>(json, "rows")),
        "notifications" => new ServerFrame.Notifications(List<NotificationSyncItem>(json, "items"), (int)(Long(json, "unread") ?? 0)),
        _ => new ServerFrame.Unknown(type),
    };

    private static ServerFrame ParseContext(JsonElement json)
    {
        var context = Get(json, "context");
        if (context.ValueKind != JsonValueKind.Object) throw new FormatException("missing context");
        double? Number(string key) => context.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        return new ServerFrame.SessionContext(Required(Long(json, "chatId"), "chatId"), Long(json, "sessionId") ?? 0, (long)(Number("usedTokens") ?? 0), (long)(Number("windowTokens") ?? 0),
            Number("cacheHitPct"), Number("costUsd") ?? 0, (long)(Number("conversationTokens") ?? 0), (long)(Number("maxTokens") ?? 0),
            context.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object ? detail.Clone() : null);
    }

    private static ServerFrame ParseNotification(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException("missing notification");
        return new ServerFrame.Notification(Str(item, "kind") ?? "", Str(item, "title") ?? "", Str(item, "body") ?? "", Long(item, "chatId"), Long(item, "id"));
    }
}

/// <summary>Builders for what the app sends (protocol.ts ClientMessage).</summary>
public static class ClientFrames
{
    // Thai text stays as it is (frames go to a socket, never into HTML): a third of the bytes of \u escapes.
    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Build(string type, Action<JsonObject>? fill = null)
    {
        var json = new JsonObject { ["type"] = type };
        fill?.Invoke(json);
        return json.ToJsonString(Compact);
    }

    public static string Hello(string token, string appVersion) => Build("hello", json =>
    {
        json["role"] = "client";
        json["token"] = token;
        json["name"] = "windows";
        json["client"] = new JsonObject { ["platform"] = "windows", ["version"] = appVersion, ["api"] = ClientApi.Version };
    });

    public static string Simple(string type) => Build(type);

    /// <summary>Any frame: <paramref name="type"/> plus the fields of <paramref name="body"/> (the management screens).</summary>
    public static string Json(string type, JsonObject? body = null) => Build(type, json =>
    {
        if (body is null) return;
        // A field left out and a null mean the same to the core: nulls stay out (nested ones are kept).
        foreach (var (key, value) in body)
        {
            if (value is not null) json[key] = value.DeepClone();
        }
    });

    /// <summary>Like <see cref="Json"/>, but a null stays a null: the core tells "leave it" (no field) from "clear it" (null), as un-nesting a session needs.</summary>
    public static string JsonKeepingNulls(string type, JsonObject body) => Build(type, json =>
    {
        foreach (var (key, value) in body) json[key] = value?.DeepClone();
    });

    public static string Presence(long? chatId, bool visible) => Build("presence", json =>
    {
        json["chatId"] = chatId is null ? null : JsonValue.Create(chatId.Value);
        json["visible"] = visible;
    });

    public static string ChatOpen(long chatId, long? sessionId = null, long? beforeId = null, long? afterId = null) => Build("chat-open", json =>
    {
        json["chatId"] = chatId;
        if (sessionId is not null) json["sessionId"] = sessionId;
        if (beforeId is not null) json["beforeId"] = beforeId;
        if (afterId is not null) json["afterId"] = afterId;
    });

    public static string ChatCreateDirect(string agent) => Build("chat-create", json =>
    {
        json["kind"] = "direct";
        json["agents"] = new JsonArray(agent);
    });

    /// <summary>
    /// A chat message. <paramref name="sessionId"/> is the exact room to send into (a side room or an
    /// older main one); the caller passes it only when the room on screen is not the main one and the
    /// core sent <c>defaultSessionId</c> — an older core would ignore it and the words would land in
    /// the wrong room. A forward passes none. This app can open side rooms, so <c>canSide</c> is set.
    /// </summary>
    public static string ChatSend(long chatId, string text, IReadOnlyList<string> attachments, string? clientId, long? replyTo = null, ForwardedFrom? forward = null, long? sessionId = null, bool first = false, string? stops = null) => Build("chat-send", json =>
    {
        json["chatId"] = chatId;
        json["text"] = text;
        if (attachments.Count > 0) json["attachments"] = new JsonArray(attachments.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
        if (clientId is not null) json["clientId"] = clientId;
        if (replyTo is not null) json["replyTo"] = replyTo;
        if (forward is not null) json["forward"] = new JsonObject { ["from"] = forward.From, ["chat"] = forward.Chat };
        if (sessionId is not null) json["sessionId"] = sessionId;
        // This app draws the question card, so the agent may ask (ask_user).
        json["canAsk"] = true;
        // This app draws the side-session card, so the agent may offer a side room (open_side_session).
        json["canSide"] = true;
        // Ahead of what waits in the queue, and the running message it replaces (send-first).
        if (first) json["first"] = true;
        if (stops is not null) json["stops"] = stops;
    });

    /// <summary>Finishes a side session now: summarise it since the last finish and report back to the main room.</summary>
    public static string SessionFinish(long sessionId) => Build("session-finish", json => json["sessionId"] = sessionId);

    public static string MessagePin(long messageId, bool pinned) => Build("message-pin", json =>
    {
        json["messageId"] = messageId;
        json["pinned"] = pinned;
    });

    /// <summary>Adds the emoji to the message, or takes it away when it is there already.</summary>
    public static string MessageReact(long messageId, string emoji) => Build("message-react", json =>
    {
        json["messageId"] = messageId;
        json["emoji"] = emoji;
    });

    public static string Rewind(long sessionId, long messageId) => Build("rewind", json =>
    {
        json["sessionId"] = sessionId;
        json["messageId"] = messageId;
    });

    public static string Search(string query) => Build("search", json => json["query"] = query);

    /// <summary>Marks these notifications read; no ids = all of them.</summary>
    public static string NotificationsRead(IReadOnlyList<long>? ids = null) => Build("notifications-read", json =>
    {
        if (ids is not null) json["ids"] = new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
    });

    public static string CodeOpen(long id, long? beforeId = null) => Build("code-open", json =>
    {
        json["id"] = id;
        if (beforeId is { } before) json["beforeId"] = before;
    });

    public static string CodeSend(long id, string text, string? clientId = null, string? style = null, IReadOnlyList<string>? off = null) => Build("code-send", json =>
    {
        json["id"] = id;
        json["text"] = text;
        if (clientId is not null) json["clientId"] = clientId;
        if (!string.IsNullOrEmpty(style)) json["style"] = style;
        if (off is { Count: > 0 }) json["off"] = new JsonArray(off.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());
        json["canAsk"] = true;
        // A session still working keeps the message until the turn is over instead of refusing it.
        json["queue"] = true;
    });

    public static string CodeQueueCancel(long id, long queueId) => Build("code-queue-cancel", json =>
    {
        json["id"] = id;
        json["queueId"] = queueId;
    });

    public static string CodeQueueResume(long id) => Build("code-queue-resume", json => json["id"] = id);

    public static string CodePlans(long id) => Build("code-plans", json => json["id"] = id);

    public static string CodePlanRead(long id, string file) => Build("code-plan-read", json =>
    {
        json["id"] = id;
        json["file"] = file;
    });

    public static string CodePlanDelete(long id, string file) => Build("code-plan-delete", json =>
    {
        json["id"] = id;
        json["file"] = file;
    });

    public static string CodeActivity(long id) => Build("code-activity", json => json["id"] = id);

    /// <summary>Asks for the text the session's model was given.</summary>
    public static string CodeContext(long id) => Build("code-context", json => json["id"] = id);

    /// <summary>With <paramref name="text"/>, the copy is sent that message at once.</summary>
    public static string CodeSessionFork(long id, string? text = null, string? clientId = null, string? style = null, IReadOnlyList<string>? off = null) => Build("code-session-fork", json =>
    {
        json["id"] = id;
        if (text is null) return;
        json["text"] = text;
        if (clientId is not null) json["clientId"] = clientId;
        if (!string.IsNullOrEmpty(style)) json["style"] = style;
        if (off is { Count: > 0 }) json["off"] = new JsonArray(off.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());
        json["canAsk"] = true;
    });

    public static string CodeTasks(long id) => Build("code-tasks", json => json["id"] = id);

    public static string CodeTaskOutput(long id, long pid) => Build("code-task-output", json =>
    {
        json["id"] = id;
        json["pid"] = pid;
    });

    public static string CodeTaskStop(long id, long pid) => Build("code-task-stop", json =>
    {
        json["id"] = id;
        json["pid"] = pid;
    });

    public static string CodeAbort(long id) => Build("code-abort", json => json["id"] = id);

    public static string Abort(long chatId) => Build("abort", json => json["chatId"] = chatId);

    /// <summary><paramref name="scope"/>: once | task | session | always (ignored when denying).</summary>
    public static string PermissionResponse(string requestId, bool allow, string scope = "once") => Build("permission-response", json =>
    {
        json["requestId"] = requestId;
        json["allow"] = allow;
        if (allow) json["scope"] = scope;
    });

    /// <summary>The sign-in card's answer (protocol.ts pc-login-done): the user finished in the window the PC opened, or gave up.</summary>
    public static string PcLoginDone(string id, string outcome) => Build("pc-login-done", json =>
    {
        json["id"] = id;
        json["outcome"] = outcome;
    });

    /// <summary>The answers to a question card, one per question; null closes it without answering.</summary>
    public static string QuestionResponse(string requestId, IReadOnlyList<QuestionAnswer>? answers) => Build("question-response", json =>
    {
        json["requestId"] = requestId;
        json["answers"] = answers is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(answers, MimiJson.Options);
    });

    public static string ApprovalDecide(long id, bool approved) => Build("approval-decide", json =>
    {
        json["id"] = id;
        json["approved"] = approved;
    });
}
