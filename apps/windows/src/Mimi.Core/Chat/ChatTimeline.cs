using System.Text.Json;
using System.Text.RegularExpressions;
using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <param name="CreatedAt">เวลาที่พิมพ์ส่ง (ISO) — ใช้เทียบกับข้อความใน log ตอน reload</param>
/// <param name="Queued">ส่งตอน AI กำลังตอบแบบ "เข้าคิว": รอคำตอบปัจจุบันจบก่อนแล้วค่อยถามต่อ</param>
/// <param name="Files">The uploaded files and the answered message, kept so a refused send can be tried again.</param>
/// <param name="SessionId">The exact room the message was sent into (a side or older session), kept so a retry sends it to the same room; null = the chat's main session.</param>
public sealed record PendingMessage(string ClientId, string Text, IReadOnlyList<string> AttachmentNames, string? Failed = null, IReadOnlyList<string>? AttachmentKinds = null, string? CreatedAt = null, bool Queued = false,
    IReadOnlyList<AttachmentView>? Files = null, long? ReplyTo = null, long? SessionId = null);

/// <param name="After">The newest message when it happened: the note stays above anything the person says later.</param>
/// <param name="Detail">Working detail (tokens, cost): shown only with "show prompt" on.</param>
public sealed record Note(string Text, bool Bad, long After = 0, bool Detail = false);

/// <summary>A task of this chat as its card shows it (the TaskView JSON, updated by the task events).</summary>
public sealed record TaskCard(string Id, JsonElement Task)
{
    public string Status => Task.TryGetProperty("status", out var status) ? status.GetString() ?? "" : "";
}

public abstract record LiveSegment
{
    public sealed record Text(string Raw) : LiveSegment
    {
        /// <summary>The text without a direction line that is still arriving.</summary>
        public string Shown => Speech.Parse(Raw, live: true).Text;
    }

    public sealed record Tool(string Id, string Name, string Arg, string? Risk, bool? Ok = null, string Output = "") : LiveSegment;

    public sealed record File(AttachmentView Attachment) : LiveSegment;

    public sealed record Card(CardView View) : LiveSegment;
}

/// <summary>
/// The thinking stretch of a streaming answer: the model's reasoning text, when it began, and when
/// it ended (null = still thinking). Only clients that declared <c>thinking</c> receive the text.
/// </summary>
public sealed record LiveThinking(string Text, DateTimeOffset StartedAt, DateTimeOffset? EndedAt = null)
{
    /// <summary>How much reasoning text one bubble keeps; the rest is dropped (the counter is unaffected).</summary>
    public const int MaxText = 16_000;

    /// <summary>A wait this short (with nothing to read) is not worth a header once the answer starts.</summary>
    public static readonly TimeSpan MinHeader = TimeSpan.FromSeconds(3);

    public bool Running => EndedAt is null;

    /// <summary>How long it thought (or has been thinking) by <paramref name="at"/>.</summary>
    public TimeSpan Elapsed(DateTimeOffset at) => (EndedAt ?? at) - StartedAt;

    public LiveThinking Grow(string more)
    {
        if (more.Length == 0 || Text.Length >= MaxText) return this;
        var all = Text + more;
        return this with { Text = all.Length > MaxText ? all[..MaxText] : all };
    }
}

public sealed record LiveBubble(
    string Agent,
    IReadOnlyList<LiveSegment> Segments,
    SpeechStyle? Speech = null,
    /// <summary>A sub-agent working for this one, shown as a small line.</summary>
    string? Helper = null,
    bool Finished = false,
    /// <summary>The thinking of this answer, while it runs and after (kept to be read).</summary>
    LiveThinking? Thinking = null,
    /// <summary>A tool whose arguments the model is writing right now (its name only).</summary>
    string? WritingTool = null)
{
    public LiveBubble(string agent) : this(agent, []) { }
}

/// <summary>
/// What one open chat looks like, folded from the frames of <c>/ws</c> (docs/native/realtime.md 4).
/// Pure data and a pure reducer, so the streaming rules are tested without a window — the same rules
/// as the Android app's ChatTimeline.kt.
/// </summary>
public sealed record ChatTimeline(
    long ChatId,
    ChatView? Chat = null,
    SessionView? Session = null,
    IReadOnlyList<ChatMessageView>? Messages = null,
    bool HasMore = false,
    bool Loaded = false,
    /// <summary>Sent by this device, not yet echoed by the core.</summary>
    IReadOnlyList<PendingMessage>? Pending = null,
    /// <summary>The answer streaming in now.</summary>
    LiveBubble? Live = null,
    /// <summary>Answers of this turn that finished before a handoff, until the turn's messages arrive.</summary>
    IReadOnlyList<LiveBubble>? Earlier = null,
    IReadOnlyList<PermissionRequest>? Permissions = null,
    bool Busy = false,
    bool Transcribing = false,
    bool Viewing = false,
    /// <summary>A handoff in flight: who passed the turn on, and to whom, until the next agent's first event.</summary>
    string? HandoffFrom = null,
    string? HandoffTo = null,
    /// <summary>A sub-agent (or skill) working for the agent that is answering.</summary>
    string? SubAgent = null,
    /// <summary>Lines under the conversation: errors, "stopped", handoffs.</summary>
    IReadOnlyList<Note>? Notes = null,
    /// <summary>The chat's pinned messages, from every session.</summary>
    IReadOnlyList<PinView>? Pins = null,
    /// <summary>False while an older session is on screen: new turns land in the newest one.</summary>
    bool Latest = true,
    /// <summary>Every session of the chat, newest first.</summary>
    IReadOnlyList<SessionView>? Sessions = null,
    /// <summary>Tasks started in this chat while it was open (task cards).</summary>
    IReadOnlyList<TaskCard>? Tasks = null,
    ServerFrame.SessionContext? Context = null,
    IReadOnlyList<QuestionRequest>? Questions = null,
    /// <summary>The chat's current main session, as the core sent it (<c>chat-history</c>/<c>chat-sessions</c>);
    /// null on an older core, which is how the app knows a <c>sessionId</c> would be ignored there.</summary>
    long? DefaultSessionId = null)
{
    public IReadOnlyList<ChatMessageView> MessageList => Messages ?? [];
    public IReadOnlyList<PendingMessage> PendingList => Pending ?? [];
    public IReadOnlyList<LiveBubble> EarlierList => Earlier ?? [];
    public IReadOnlyList<PermissionRequest> PermissionList => Permissions ?? [];
    public IReadOnlyList<QuestionRequest> QuestionList => Questions ?? [];
    public IReadOnlyList<Note> NoteList => Notes ?? [];
    public IReadOnlyList<PinView> PinList => Pins ?? [];
    public IReadOnlyList<SessionView> SessionList => Sessions ?? [];
    public IReadOnlyList<TaskCard> TaskList => Tasks ?? [];
    public long? LastMessageId => MessageList.Count > 0 ? MessageList[^1].Id : null;

    /// <summary>The room on screen is a side room.</summary>
    public bool ShowingSide => Session is { Side: true };

    /// <summary>
    /// The room on screen is the chat's main room: the core's <see cref="DefaultSessionId"/> says so
    /// when it sent one; on an older core the newest room is the main one, as before.
    /// </summary>
    public bool ShowingMain => Session is { } shown && (DefaultSessionId is { } main ? shown.Id == main : Latest && !shown.Side);

    /// <summary>
    /// The waiting messages of the room on screen: one sent into an exact room is drawn (and cancelled)
    /// only there, any other only in the main room. An older core names no rooms, so it shows them all.
    /// </summary>
    public IReadOnlyList<PendingMessage> RoomPending => PendingList.Where(InRoom).ToList();

    private bool InRoom(PendingMessage sent) =>
        Session is not { } shown || (sent.SessionId is { } room ? shown.Id == room : DefaultSessionId is not { } main || shown.Id == main);

    /// <summary>Is <paramref name="shownId"/> the main room, by the core's word when there is one, else by the list's first room?</summary>
    private static bool ComputeLatest(long? shownId, long? defaultId, IReadOnlyList<SessionView> sessions) =>
        shownId is null || (defaultId is { } main ? shownId == main : sessions.Count == 0 || sessions[0].Id == shownId);

    public ChatTimeline AddPending(PendingMessage message) => this with { Pending = [.. PendingList, message] };

    /// <summary>Removes "on its way" bubbles of messages dropped from the server's queue. A refused one stays: it holds the only copy of the words.</summary>
    public ChatTimeline DropPending(IReadOnlySet<string> clientIds) =>
        PendingList.Any(sent => sent.Failed is null && clientIds.Contains(sent.ClientId))
            ? this with { Pending = PendingList.Where(sent => sent.Failed is not null || !clientIds.Contains(sent.ClientId)).ToList() }
            : this;

    public ChatTimeline ReplacePending(string clientId, PendingMessage? next) => this with
    {
        Pending = PendingList.Select(sent => sent.ClientId == clientId ? next : sent).OfType<PendingMessage>().ToList(),
    };

    /// <summary>A rewind took this message and everything after it out of the conversation.</summary>
    public ChatTimeline Without(long fromId) => fromId <= 0 || MessageList.All(message => message.Id < fromId) ? this : this with
    {
        Messages = MessageList.Where(message => message.Id < fromId).ToList(),
        Live = null,
        Earlier = [],
        Notes = NoteList.Where(note => note.After < fromId).ToList(),
    };

    private static IReadOnlyList<ChatMessageView> MergeById(IReadOnlyList<ChatMessageView> a, IReadOnlyList<ChatMessageView> b)
    {
        var byId = new Dictionary<long, ChatMessageView>();
        foreach (var message in a) byId[message.Id] = message;
        foreach (var message in b) byId[message.Id] = message;
        return byId.Values.OrderBy(message => message.Id).ToList();
    }

    private static IReadOnlyList<PermissionRequest> AddPermission(IReadOnlyList<PermissionRequest> list, IEnumerable<PermissionRequest> more) =>
        list.Concat(more).DistinctBy(request => request.Id).ToList();

    internal static string PreviewOf(JsonElement input)
    {
        var text = input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : input.ToString();
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 160 ? text[..160] + "…" : text;
    }

    public static LiveBubble ToBubble(LiveTurnView live)
    {
        var segments = new List<LiveSegment>();
        foreach (var tool in live.Tools ?? []) segments.Add(new LiveSegment.Tool(tool.Id, tool.Name, tool.Arg, tool.Risk, tool.Ok, tool.Output));
        foreach (var file in live.Attachments ?? []) segments.Add(new LiveSegment.File(file));
        foreach (var card in live.Cards ?? []) segments.Add(new LiveSegment.Card(card));
        if (live.Text.Length > 0) segments.Add(new LiveSegment.Text(live.Text));
        // The core says whether it is thinking and since when, so a late join shows the same seconds.
        LiveThinking? thinking = live.Thinking && live.ThinkingSince is { } since && DateTimeOffset.TryParse(since, out var started)
            ? new LiveThinking("", started)
            : null;
        // An older core sends no thinking fields at all: while nothing is on screen yet, the wait still
        // counts (from now: the real start was before this connection and is not known).
        if (thinking is null && live.Text.Length == 0 && (live.Tools?.Count ?? 0) == 0) thinking = new LiveThinking("", DateTimeOffset.Now);
        return new LiveBubble(live.Agent, segments, live.Speech, Thinking: thinking, WritingTool: live.WritingTool is { Length: > 0 } writing ? writing : null);
    }

    /// <summary>True when the frame belongs to this chat's session on screen (an older session's events are ignored).</summary>
    private bool Showing(long chatId, long sessionId) => chatId == ChatId && (Session is null || sessionId == 0 || Session.Id == sessionId);

    /// <summary>The same rule as <see cref="Reduce"/> uses to ignore another room's frames.</summary>
    public bool Shows(long chatId, long sessionId) => Showing(chatId, sessionId);

    /// <summary>
    /// Folds a run of streamed text into the open answer at once: the view model collects the deltas of one
    /// UI turn and draws them together, instead of concatenating the whole answer for every token.
    /// </summary>
    public ChatTimeline AppendText(long chatId, long sessionId, string agent, string text, DateTimeOffset? at = null) =>
        text.Length == 0 || !Showing(chatId, sessionId) ? this : Apply(agent, new AgentEvent.TextDelta(text), at ?? DateTimeOffset.Now);

    /// <summary>The same for the model's thinking, which is drawn (and throttled) like text.</summary>
    public ChatTimeline AppendReasoning(long chatId, long sessionId, string agent, string text, DateTimeOffset? at = null) =>
        text.Length == 0 || !Showing(chatId, sessionId) ? this : Apply(agent, new AgentEvent.ReasoningDelta(text), at ?? DateTimeOffset.Now);

    /// <summary>
    /// Everything but the streaming bubble is as in <paramref name="other"/>: only the live row needs drawing,
    /// so the rest of a long chat is not parsed and compared again.
    /// </summary>
    public bool SameExceptLive(ChatTimeline other) => (this with { Live = other.Live }) == other;

    /// <param name="at">The clock for "thinking for N s" (a test passes its own; left out = now).</param>
    public ChatTimeline Reduce(ServerFrame frame, DateTimeOffset? at = null) => frame switch
    {
        ServerFrame.ChatHistory history => history.Chat.Id != ChatId ? this : OnHistory(history),
        ServerFrame.ChatSession next => next.ChatId != ChatId ? this : OnChatSession(next),
        ServerFrame.ChatSessions sessions => sessions.ChatId != ChatId ? this : OnSessions(sessions),
        ServerFrame.SessionContext context => context.ChatId == ChatId && (Session is null || context.SessionId == Session.Id) ? this with { Context = context } : this,
        ServerFrame.MessageMarks marks => marks.ChatId != ChatId ? this : this with
        {
            Pins = marks.Pins,
            Messages = MessageList.Select(message => message.Id == marks.MessageId ? message with { Pinned = marks.Pinned, Reactions = marks.Reactions } : message).ToList(),
        },
        ServerFrame.ChatMessage message => message.ChatId != ChatId ? this : OnMessage(message),
        ServerFrame.ChatEvent chatEvent => !Showing(chatEvent.ChatId, chatEvent.SessionId) ? this : Apply(chatEvent.Agent, chatEvent.Event, at ?? DateTimeOffset.Now),
        ServerFrame.ChatTurnMessages turn => !Showing(turn.ChatId, turn.SessionId) ? this : OnTurnMessages(turn),
        ServerFrame.Busy { ChatId: null } => this with { Busy = false, Transcribing = false, Viewing = false, HandoffFrom = null, HandoffTo = null, SubAgent = null },
        ServerFrame.Busy busy when busy.ChatId != ChatId => this,
        ServerFrame.Busy { Done: true } => this with { Busy = false, Transcribing = false, Viewing = false, HandoffFrom = null, HandoffTo = null, SubAgent = null, Live = Live is { Finished: true } ? Live : null },
        ServerFrame.Busy => this with { Busy = true },
        ServerFrame.Transcribing transcribing => transcribing.ChatId == ChatId ? this with { Transcribing = transcribing.On } : this,
        ServerFrame.Viewing viewing => viewing.ChatId == ChatId ? this with { Viewing = viewing.On } : this,
        ServerFrame.PermissionResolved resolved => this with { Permissions = PermissionList.Where(request => request.Id != resolved.RequestId).ToList() },
        ServerFrame.QuestionResolved resolved when QuestionList.Any(request => request.Id == resolved.RequestId) => this with { Questions = QuestionList.Where(request => request.Id != resolved.RequestId).ToList() },
        ServerFrame.Error error => OnError(error),
        ServerFrame.Welcome welcome => OnWelcome(welcome),
        _ => this,
    };

    /// <summary>
    /// A new connection starts from what the core says is still open: a question answered while this app was away
    /// goes, and what was "going on" (transcribing, a handoff) is forgotten — the frame that ended it may be lost.
    /// Another chat's question is not drawn here; one that belongs to no chat (background work) is, as on the web.
    /// </summary>
    private ChatTimeline OnWelcome(ServerFrame.Welcome welcome) => this with
    {
        Permissions = AddPermission([], welcome.PendingPermissions.Where(request => request.ChatId is null || request.ChatId == ChatId)),
        Questions = (welcome.PendingQuestions ?? []).Where(request => request.ChatId == ChatId).ToList(),
        Busy = welcome.BusyChats.Contains(ChatId),
        Transcribing = false,
        Viewing = false,
        HandoffFrom = null,
        HandoffTo = null,
        SubAgent = null,
    };

    /// <summary>
    /// The session list changed (a side room opened or finished, a room elsewhere changed): take the
    /// server's list and the flags of the room on screen — never switch rooms for it.
    /// </summary>
    private ChatTimeline OnSessions(ServerFrame.ChatSessions frame)
    {
        var sessions = frame.Sessions.Count > 0 ? frame.Sessions : SessionList;
        var main = frame.DefaultSessionId ?? DefaultSessionId;
        // The room on screen keeps its messages; only its flags follow the new list.
        var shown = Session is { } current ? sessions.FirstOrDefault(entry => entry.Id == current.Id) ?? current : null;
        return this with
        {
            Session = shown,
            Sessions = sessions,
            DefaultSessionId = main,
            Latest = ComputeLatest(shown?.Id, main, sessions),
        };
    }

    /// <summary>
    /// One session changed. The core sends this only for the chat's current main session, so it never
    /// names the side room on screen: a different room joins the list (and can end the "latest" of the
    /// room on screen) but the screen stays. Only a started room replaces the main room the person is
    /// looking at, as before — a frame that merely flags another room must not move <see cref="Session"/>
    /// (not even with <c>Started = false</c>) while its messages stay on screen.
    /// </summary>
    private ChatTimeline OnChatSession(ServerFrame.ChatSession next)
    {
        var sessions = PutSession(next.Session);
        // A core with side rooms sends this for its main room only, so this is the main room now — also
        // after it started a new one by itself, which no other frame announces. Keeping the old id would
        // name the new room on every send, and a named room is never rolled over again.
        var main = DefaultSessionId is null || next.Session.Side ? DefaultSessionId : next.Session.Id;
        var known = this with { Sessions = sessions, DefaultSessionId = main };
        if (Session is null) return known with { Session = next.Session, Latest = ComputeLatest(next.Session.Id, main, sessions) };
        if (next.Session.Id == Session.Id) return known with { Session = next.Session };
        if (!Latest || !next.Started) return known with { Latest = ComputeLatest(Session.Id, main, sessions) };
        return known with { Session = next.Session, Messages = [], Live = null, Notes = [], Latest = true };
    }

    /// <summary>A session's flags changed (pin, chapter, unread…): keep the menu in step with the server.</summary>
    private IReadOnlyList<SessionView> PutSession(SessionView next)
    {
        var list = SessionList.ToList();
        var index = list.FindIndex(entry => entry.Id == next.Id);
        if (index < 0) list.Insert(0, next);
        else list[index] = next;
        return list;
    }

    private ChatTimeline OnHistory(ServerFrame.ChatHistory frame)
    {
        // The main room by the core's word when it sends one; an older core sends none, and the list's
        // first room (the newest) is the main one then, as before.
        var main = frame.DefaultSessionId ?? DefaultSessionId;
        var sessions = frame.Sessions.Count > 0 ? frame.Sessions : SessionList;
        if (frame.BeforeId is not null) return this with
        {
            Messages = MergeById(frame.Messages, MessageList),
            HasMore = frame.HasMore,
            Sessions = sessions,
            DefaultSessionId = main,
            Latest = ComputeLatest(Session?.Id, main, sessions),
        };
        // Catching up after a gap (realtime.md 7.3): the messages join the ones on screen, but the streaming
        // answer is the core's snapshot — the bubble here missed whatever came in between, or the turn ended.
        if (frame.AfterId is not null && frame.Session?.Id == Session?.Id) return this with
        {
            Chat = frame.Chat,
            Messages = MergeById(MessageList, frame.Messages),
            Loaded = true,
            Pins = frame.Pins ?? PinList,
            Sessions = sessions,
            DefaultSessionId = main,
            Latest = ComputeLatest(frame.Session?.Id, main, sessions),
            Live = frame.Live is not null ? ToBubble(frame.Live) : null,
            Earlier = [],
            Permissions = AddPermission(PermissionList, frame.Live?.PendingPermissions ?? []),
            // The core's snapshot is the whole truth here: one answered meanwhile is no longer in it.
            Questions = frame.Live?.PendingQuestions ?? [],
            Pending = PendingList.Where(sent => !ConfirmedBy(frame.Messages, sent)).ToList(),
        };
        return this with
        {
            Chat = frame.Chat,
            Session = frame.Session,
            Latest = ComputeLatest(frame.Session?.Id, main, sessions),
            DefaultSessionId = main,
            Sessions = sessions,
            Context = Context is not null && Context.SessionId == frame.Session?.Id ? Context : null,
            Pins = frame.Pins ?? PinList,
            Messages = frame.Messages,
            HasMore = frame.HasMore,
            Loaded = true,
            Live = frame.Live is not null ? ToBubble(frame.Live) : Busy && Live is { Finished: false } ? Live : null,
            Permissions = frame.Live?.PendingPermissions ?? PermissionList,
            Questions = frame.Live?.PendingQuestions ?? [],
            // What was sent but never echoed is gone once the log says so: a stored user message is
            // this pending one when the log still carries its client id, or when the same words were
            // stored at or after the moment they were typed (the web's pruneConfirmed rule).
            Pending = PendingList.Where(sent => !ConfirmedBy(frame.Messages, sent)).ToList(),
        };
    }

    /// <summary>Whether a full-reload page already contains the message a pending bubble stands for.</summary>
    internal static bool ConfirmedBy(IReadOnlyList<ChatMessageView> messages, PendingMessage sent)
    {
        foreach (var message in messages)
        {
            if (message.Role != "user") continue;
            if (message.ClientId is { } id && id == sent.ClientId) return true;
            if (message.Text != sent.Text) continue;
            if (!DateTimeOffset.TryParse(message.CreatedAt, out var at) || !DateTimeOffset.TryParse(sent.CreatedAt, out var typedAt)) return true;
            if (at.ToUnixTimeMilliseconds() >= typedAt.ToUnixTimeMilliseconds() - 10_000) return true;
        }
        return false;
    }

    /// <summary>task-start / -update carry the whole task; the others patch a part of the card.</summary>
    private IReadOnlyList<TaskCard> OnTask(AgentEvent.Task task)
    {
        var json = task.Json;
        if (json.TryGetProperty("task", out var whole) && whole.ValueKind == JsonValueKind.Object && whole.TryGetProperty("id", out var wholeId))
        {
            var id = wholeId.GetString() ?? "";
            var card = new TaskCard(id, whole.Clone());
            return TaskList.Any(entry => entry.Id == id) ? TaskList.Select(entry => entry.Id == id ? card : entry).ToList() : [.. TaskList, card];
        }
        if (!json.TryGetProperty("taskId", out var taskId)) return TaskList;
        var key = taskId.GetString() ?? "";
        var known = TaskList.FirstOrDefault(entry => entry.Id == key);
        if (known is null) return TaskList;
        var node = System.Text.Json.Nodes.JsonNode.Parse(known.Task.GetRawText())!.AsObject();
        switch (task.Type)
        {
            case "task-step" when json.TryGetProperty("step", out var step):
            {
                var steps = node["steps"] as System.Text.Json.Nodes.JsonArray ?? [];
                var stepId = step.TryGetProperty("id", out var sid) ? sid.GetString() : null;
                var at = steps.Select((entry, index) => (entry, index)).FirstOrDefault(pair => pair.entry?["id"]?.GetValue<string>() == stepId).index;
                var parsed = System.Text.Json.Nodes.JsonNode.Parse(step.GetRawText());
                if (stepId is not null && steps.Any(entry => entry?["id"]?.GetValue<string>() == stepId)) steps[at] = parsed;
                else steps.Add(parsed);
                node["steps"] = steps.DeepClone();
                break;
            }
            case "task-plan" when json.TryGetProperty("plan", out var plan):
                node["plan"] = System.Text.Json.Nodes.JsonNode.Parse(plan.GetRawText());
                break;
            case "task-receipt" when json.TryGetProperty("receipt", out var receipt):
                node[json.TryGetProperty("undo", out var undo) && undo.ValueKind == JsonValueKind.True ? "undoReceipt" : "receipt"] = System.Text.Json.Nodes.JsonNode.Parse(receipt.GetRawText());
                break;
            case "task-finish":
                if (json.TryGetProperty("status", out var status)) node["status"] = status.GetString();
                if (json.TryGetProperty("receipt", out var final)) node["receipt"] = System.Text.Json.Nodes.JsonNode.Parse(final.GetRawText());
                break;
        }
        var updated = new TaskCard(key, JsonDocument.Parse(node.ToJsonString()).RootElement.Clone());
        return TaskList.Select(entry => entry.Id == key ? updated : entry).ToList();
    }

    private ChatTimeline OnMessage(ServerFrame.ChatMessage frame)
    {
        // The echo belongs to a session that is not on screen (an older one is open): the pending
        // bubble stays — dropping it here is how a sent message used to vanish for good, because
        // this frame is the only echo and the turn batch carries just the assistant replies.
        if (!Showing(frame.ChatId, frame.SessionId)) return this;
        var rest = frame.Message.ClientId is null
            ? PendingList
            : PendingList.Where(sent => sent.ClientId != frame.Message.ClientId).ToList();
        return this with { Pending = rest, Messages = MergeById(MessageList, [frame.Message]) };
    }

    private ChatTimeline OnTurnMessages(ServerFrame.ChatTurnMessages turn)
    {
        // A turn that failed is stored as a message with its code, so the same text must not
        // also stay on screen as the live event's transient note.
        var said = turn.Messages.Select(message => message.Text).Where(text => text.Length > 0)
            .SelectMany(text => Failures.Stored(text) is { } failure ? [text, failure] : new[] { text }).ToHashSet(StringComparer.Ordinal);
        var notes = NoteList.Where(note => !note.Bad || !said.Contains(note.Text)).ToList();
        return this with { Messages = MergeById(MessageList, turn.Messages), Live = null, Earlier = [], Notes = notes };
    }

    private ChatTimeline OnError(ServerFrame.Error frame)
    {
        if (frame.ClientId is not null && PendingList.Any(sent => sent.ClientId == frame.ClientId))
        {
            // The code goes with the message, so a failed send says why (E-TIMEOUT, E-NETWORK…).
            return this with { Pending = PendingList.Select(sent => sent.ClientId == frame.ClientId ? sent with { Failed = frame.Code is null ? frame.Message : $"[{frame.Code}] {frame.Message}" } : sent).ToList() };
        }
        if (frame.ChatId == ChatId) return this with { Notes = [.. NoteList, new Note($"[{frame.Code ?? "E-INTERNAL"}] {frame.Message}", true, LastMessageId ?? 0)] };
        return this;
    }

    /// <summary>What the turn used, as the web's line under an answer.</summary>
    private Note UsageNote(int rounds, TurnUsage usage)
    {
        var cache = usage.InputTokens > 0 ? Math.Round(100.0 * usage.CachedTokens / usage.InputTokens) : 0;
        var cost = usage.CostUsd.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
        return new Note(Loc.T("chat.turn_usage", ("rounds", rounds), ("input", usage.InputTokens), ("cache", cache), ("output", usage.OutputTokens), ("cost", cost)), false, LastMessageId ?? 0, Detail: true);
    }

    /// <summary>A model change is always visible, with what happened and when the old one may return.</summary>
    private Note SwitchNote(AgentEvent.ModelSwitch change)
    {
        var reset = change.ResetAt is { } until
            ? Loc.T("chat.model_switch_back", ("time", DateTimeOffset.FromUnixTimeMilliseconds(until).ToLocalTime().ToString("HH:mm")))
            : "";
        return new Note(Loc.T("chat.model_switched", ("from", change.From), ("to", change.To), ("reason", change.Reason), ("code", change.Code), ("reset", reset)), false, LastMessageId ?? 0);
    }

    /// <summary>A peer's objection is shown in the room at once, with the reason and its source.</summary>
    private Note ObjectionNote(AgentEvent.TeamObjection objection)
    {
        var evidence = objection.Evidence.Length > 0 ? $" ({objection.Evidence})" : "";
        return new Note(Loc.T("chat.team_objection", ("reason", objection.Reason), ("evidence", evidence)), false, LastMessageId ?? 0);
    }

    /// <summary>The thinking stretch ends (answer text, a finished tool call, the end of the run).</summary>
    private static LiveThinking? Settled(LiveThinking? thinking, DateTimeOffset at)
    {
        if (thinking is not { Running: true } running) return thinking;
        // A quick answer with nothing to read shows no header at all; anything worth reading stays.
        if (at - running.StartedAt < LiveThinking.MinHeader && running.Text.Length == 0) return null;
        return running with { EndedAt = at };
    }

    private ChatTimeline Apply(string agent, AgentEvent agentEvent, DateTimeOffset at)
    {
        switch (agentEvent)
        {
            case AgentEvent.RunStart start:
                return this with
                {
                    Earlier = Live is { Finished: true } ? [.. EarlierList, Live] : EarlierList,
                    // The wait shows from the first moment, even for a model that never sends thinking text.
                    Live = new LiveBubble(start.Agent.Length > 0 ? start.Agent : agent, [], Thinking: new LiveThinking("", at)),
                    Busy = true,
                    HandoffFrom = null,
                    HandoffTo = null,
                    SubAgent = null,
                };
            case AgentEvent.TextDelta delta:
            {
                var bubble = Live ?? new LiveBubble(agent);
                var segments = bubble.Segments.ToList();
                if (segments.Count > 0 && segments[^1] is LiveSegment.Text last) segments[^1] = new LiveSegment.Text(last.Raw + delta.Text);
                else segments.Add(new LiveSegment.Text(delta.Text));
                // The answer began: thinking is over and no tool is being written any more.
                return this with { Live = bubble with { Segments = segments, Thinking = Settled(bubble.Thinking, at), WritingTool = null } };
            }
            case AgentEvent.ReasoningDelta thought:
            {
                var bubble = Live ?? new LiveBubble(agent);
                // More thinking of the same stretch grows it; thinking after an answer or a tool call
                // is a new stretch (its own counter), with what was thought before kept above it.
                // An empty delta is only the "thinking began" signal: it starts the line, never a stretch.
                var thinking = bubble.Thinking switch
                {
                    { Running: true } running => running.Grow(thought.Text),
                    { } ended => thought.Text.Length == 0 ? ended : new LiveThinking(ended.Text, at).Grow(thought.Text),
                    null => new LiveThinking(thought.Text, at),
                };
                return this with { Live = bubble with { Thinking = thinking } };
            }
            case AgentEvent.ToolInputStart writing:
            {
                var bubble = Live ?? new LiveBubble(agent);
                return this with { Live = bubble with { WritingTool = writing.Name } };
            }
            case AgentEvent.ToolCall call:
            {
                var bubble = Live ?? new LiveBubble(agent);
                // The arguments are complete: nothing is being written any more.
                return this with { Live = bubble with { Segments = [.. bubble.Segments, new LiveSegment.Tool(call.Id, call.Name, PreviewOf(call.Input), call.Risk)], WritingTool = null, Thinking = Settled(bubble.Thinking, at) } };
            }
            case AgentEvent.ToolResult result:
                if (Live is null) return this;
                return this with
                {
                    Live = Live with
                    {
                        Segments = Live.Segments.Select(segment => segment is LiveSegment.Tool tool && tool.Id == result.CallId
                            ? tool with { Ok = result.Ok, Output = result.Output.Length > 4000 ? result.Output[..4000] : result.Output }
                            : segment).ToList(),
                    },
                };
            case AgentEvent.Attachment file:
            {
                var bubble = Live ?? new LiveBubble(agent);
                return this with { Live = bubble with { Segments = [.. bubble.Segments, new LiveSegment.File(file.File)] } };
            }
            case AgentEvent.Card card:
            {
                var bubble = Live ?? new LiveBubble(agent);
                return this with { Live = bubble with { Segments = [.. bubble.Segments, new LiveSegment.Card(card.View)] } };
            }
            case AgentEvent.Question asked:
                return this with { Questions = QuestionList.Concat([asked.Request]).DistinctBy(entry => entry.Id).ToList() };
            case AgentEvent.Permission permission:
                return this with { Permissions = AddPermission(PermissionList, [permission.Request]) };
            case AgentEvent.Task task:
                return this with { Tasks = OnTask(task) };
            case AgentEvent.PermissionDecision decision:
                return this with { Permissions = PermissionList.Where(request => request.Id != decision.RequestId).ToList() };
            case AgentEvent.Activity activity:
            {
                var withHelper = Live is not null ? this with { Live = Live with { Helper = activity.Agent } } : this;
                withHelper = withHelper with { SubAgent = activity.Event is AgentEvent.RunFinish ? null : activity.Agent };
                // A sub-agent's permission question is the user's to answer too.
                return activity.Event switch
                {
                    AgentEvent.Permission inner => withHelper with { Permissions = AddPermission(PermissionList, [inner.Request]) },
                    AgentEvent.PermissionDecision inner => withHelper with { Permissions = PermissionList.Where(request => request.Id != inner.RequestId).ToList() },
                    AgentEvent.TeamObjection inner => withHelper with { Notes = [.. NoteList, ObjectionNote(inner)] },
                    AgentEvent.ModelSwitch inner => withHelper with { Notes = [.. NoteList, SwitchNote(inner)] },
                    _ => withHelper,
                };
            }
            case AgentEvent.TeamObjection objection:
                return this with { Notes = [.. NoteList, ObjectionNote(objection)] };
            case AgentEvent.ModelSwitch change:
                return this with { Notes = [.. NoteList, SwitchNote(change)] };
            case AgentEvent.RunFinish finish:
            {
                var bubble = Live ?? new LiveBubble(agent);
                // The final text replaces what streamed in (it lacks the direction line for sure).
                var segments = bubble.Segments.ToList();
                if (finish.Text.Length > 0)
                {
                    var lastText = segments.FindLastIndex(segment => segment is LiveSegment.Text);
                    if (lastText >= 0) segments[lastText] = new LiveSegment.Text(finish.Text);
                    else segments.Add(new LiveSegment.Text(finish.Text));
                }
                Note? note = finish.Reason switch
                {
                    "error" => new Note(Failures.Said(finish.ErrorCode, finish.Error), true),
                    "handoff" when finish.HandoffTo is not null => new Note($"↪ {Loc.T("chat.handed_to")} {finish.HandoffTo}", false),
                    "handoff" or "stop" => null,
                    // เหตุผลที่ผู้ใช้ตั้งใจให้หยุดหรืองบที่ตั้งไว้ บอกเฉย ๆ เหมือนบรรทัด "ถูกสั่งหยุด" ของเว็บ (app.js REASONS)
                    "aborted" => new Note(Loc.T("chat.stopped_on_request"), false),
                    "max_rounds" => new Note(Loc.T("chat.reached_the_round_limit"), false),
                    "max_tokens" => new Note(Loc.T("chat.reached_the_token_budget"), false),
                    "trace_budget" => new Note(Loc.T("chat.used_up_this_turns_budget"), false),
                    _ => new Note($"{Loc.T("chat.stopped")}: {finish.Reason}", true),
                };
                var handingOff = finish.Reason == "handoff" && finish.HandoffTo is not null;
                var notes = note is null ? NoteList : [.. NoteList, note with { After = LastMessageId ?? 0 }];
                if (finish.Usage is { } usage && usage.InputTokens + usage.OutputTokens > 0) notes = [.. notes, UsageNote(finish.Rounds, usage)];
                return this with
                {
                    Live = bubble with { Segments = segments, Speech = finish.Speech ?? bubble.Speech, Finished = true, Thinking = Settled(bubble.Thinking, at), WritingTool = null },
                    Notes = notes,
                    HandoffFrom = handingOff ? bubble.Agent : null,
                    HandoffTo = handingOff ? finish.HandoffTo : null,
                    SubAgent = null,
                };
            }
            default:
                return this;
        }
    }
}
