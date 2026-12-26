using System.Text.Json;
using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>One line of a Code session, drawn like a terminal: what was said, a command with its output, a notice.</summary>
public abstract record CodeLine
{
    /// <param name="Mine">Sent from this window and not yet echoed (or refused: <paramref name="Failed"/> says why).</param>
    public sealed record User(string Text, string? ClientId = null, string? Failed = null, bool Mine = false) : CodeLine;

    public sealed record Reply(string Text) : CodeLine;

    /// <summary>A tool the agent used: <paramref name="Line"/> reads like a shell line; <paramref name="Ok"/> is null while it runs.</summary>
    /// <param name="Todos">The task list a <c>todo_write</c> call carries (<see cref="CodeTodos"/>).</param>
    public sealed record Command(string Id, string Name, string Line, bool? Ok = null, string Output = "", IReadOnlyList<DiffLine>? Diff = null, IReadOnlyList<TodoItem>? Todos = null) : CodeLine;

    public sealed record Notice(string Text, bool Bad) : CodeLine;

    /// <summary>Where a turn that changed files ends: the box with what it changed is drawn here.</summary>
    public sealed record TurnEnd(string Turn, int Version = 0) : CodeLine;

    /// <summary>
    /// True when both would be drawn the same. A record compares its lists by reference, and a stored command makes
    /// its diff anew each time it is read, so those are compared by what is in them.
    /// </summary>
    public static bool Same(CodeLine a, CodeLine b) => (a, b) switch
    {
        (Command x, Command y) => x with { Diff = null, Todos = null } == y with { Diff = null, Todos = null } && SameList(x.Diff, y.Diff) && SameList(x.Todos, y.Todos),
        _ => a == b,
    };

    private static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) =>
        ReferenceEquals(a, b) || (a ?? []).SequenceEqual(b ?? []);
}

/// <summary>
/// What one open Code session looks like, folded from the <c>code-*</c> frames (docs/native/api-contract.md).
/// Pure data and a pure reducer like <see cref="ChatTimeline"/>, so the streaming rules are tested without a window.
/// The stored messages come first, then what streams in this turn, then what was sent and not yet echoed.
/// </summary>
public sealed record CodeTimeline(
    long SessionId,
    CodeSessionView? Session = null,
    IReadOnlyList<ChatMessageView>? Messages = null,
    bool HasMore = false,
    bool Loaded = false,
    /// <summary>The session was deleted (or archived away) under this window.</summary>
    bool Gone = false,
    bool Busy = false,
    IReadOnlyList<PendingMessage>? Pending = null,
    /// <summary>This turn so far, until the stored replies arrive.</summary>
    IReadOnlyList<CodeLine>? Live = null,
    IReadOnlyList<PermissionRequest>? Permissions = null,
    IReadOnlyList<CodeLine.Notice>? Notices = null,
    IReadOnlyList<QuestionRequest>? Questions = null)
{
    // The same cut as the core's (code-tool-detail.ts), so a command reads the same live and reopened.
    private const int OutputHead = 6000;
    private const int OutputTail = 2000;

    private static string Clip(string output) =>
        output.Length <= OutputHead + OutputTail ? output : $"{output[..OutputHead]}\n…\n{output[^OutputTail..]}";

    public IReadOnlyList<ChatMessageView> MessageList => Messages ?? [];
    public IReadOnlyList<PendingMessage> PendingList => Pending ?? [];
    public IReadOnlyList<CodeLine> LiveList => Live ?? [];
    public IReadOnlyList<PermissionRequest> PermissionList => Permissions ?? [];
    public IReadOnlyList<CodeLine.Notice> NoticeList => Notices ?? [];
    public IReadOnlyList<QuestionRequest> QuestionList => Questions ?? [];

    public CodeTimeline AddPending(PendingMessage message) => this with { Pending = [.. PendingList, message] };

    /// <summary>Everything to draw, top to bottom.</summary>
    /// <param name="ends">Which turns get a <see cref="CodeLine.TurnEnd"/> after their last stored message.</param>
    public IReadOnlyList<CodeLine> Lines(Func<string, bool>? ends = null)
    {
        var lines = new List<CodeLine>();
        var all = MessageList;
        for (var i = 0; i < all.Count; i++)
        {
            var start = lines.Count;
            lines.AddRange(LinesOf(all[i]));
            if (ends is null || all[i].TraceId is not { } turn || (i + 1 < all.Count && all[i + 1].TraceId == turn) || !ends(turn)) continue;
            // Before a failure, so that it stays the last line ("try again" looks there).
            var at = start < lines.Count && lines[start] is CodeLine.Notice { Bad: true } ? start : lines.Count;
            lines.Insert(at, new CodeLine.TurnEnd(turn));
        }
        lines.AddRange(LiveList);
        foreach (var sent in PendingList) lines.Add(new CodeLine.User(sent.Text, sent.ClientId, sent.Failed, Mine: true));
        lines.AddRange(NoticeList);
        return lines;
    }

    /// <summary>A stored message as lines: a user's words, or what the agent said and then the tools it went on to use.</summary>
    public static IEnumerable<CodeLine> LinesOf(ChatMessageView message)
    {
        if (message.Role == "user")
        {
            yield return new CodeLine.User(message.Text, message.ClientId);
            yield break;
        }
        if (Failures.Stored(message.Text) is { } failure) yield return new CodeLine.Notice(failure, true);
        else if (message.Text.Length > 0) yield return new CodeLine.Reply(message.Text);
        foreach (var tool in message.ToolList) yield return StoredCommand(tool);
    }

    private static CodeLine.Command StoredCommand(ToolSummary tool)
    {
        // A shell or file tool reads the same as when it streamed in; the others keep the core's own summary.
        var line = OwnLine(tool.Name, tool.Input) ?? (tool.Summary.Length > 0 ? $"{tool.Name}  {tool.Summary}" : tool.Name);
        return new CodeLine.Command(tool.Id, tool.Name, line, tool.Ok, tool.Output, CodeDiff.Of(tool.Name, tool.Input), CodeTodos.Read(tool.Name, tool.Input));
    }

    /// <summary>The line of a tool call: the command of a shell tool, otherwise the tool's name and what it was given.</summary>
    public static string CommandOf(string name, JsonElement input)
    {
        if (OwnLine(name, input) is { } own) return own;
        var preview = ChatTimeline.PreviewOf(input);
        return preview.Length > 0 ? $"{name} {preview}" : name;
    }

    /// <summary>A shell tool's command, or a file tool and its files (the change itself is drawn below); null for the rest.</summary>
    private static string? OwnLine(string name, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return null;
        // The questions themselves, not their JSON: the card below shows the answers to pick from.
        if (name == "ask_user" && input.TryGetProperty("questions", out var asked) && asked.ValueKind == JsonValueKind.Array)
            return $"{name}  {string.Join(" · ", asked.EnumerateArray().Select(entry => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("question", out var words) ? words.ToString() : ""))}";
        if (name is "run_shell" or "shell" or "bash")
            return input.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String ? command.GetString() ?? "" : null;
        var files = CodeDiff.Of(name, input).Where(line => line.Kind == DiffKind.File).Select(line => line.Text).Distinct().ToList();
        return files.Count > 0 ? $"{name} {string.Join(", ", files)}" : null;
    }

    private static IReadOnlyList<ChatMessageView> Merge(IReadOnlyList<ChatMessageView> a, IReadOnlyList<ChatMessageView> b)
    {
        var byId = new Dictionary<long, ChatMessageView>();
        foreach (var message in a) byId[message.Id] = message;
        foreach (var message in b) byId[message.Id] = message;
        return byId.Values.OrderBy(message => message.Id).ToList();
    }

    public CodeTimeline Reduce(ServerFrame frame) => frame switch
    {
        ServerFrame.CodeHistory history when history.Id == SessionId => OnHistory(history),
        ServerFrame.CodeMessage message when message.Id == SessionId => this with
        {
            Pending = message.Message.ClientId is null ? PendingList : PendingList.Where(sent => sent.ClientId != message.Message.ClientId).ToList(),
            Messages = Merge(MessageList, [message.Message]),
        },
        ServerFrame.CodeEvent codeEvent when codeEvent.Id == SessionId => Apply(codeEvent.Event),
        ServerFrame.CodeTurnMessages turn when turn.Id == SessionId => OnTurnMessages(turn),
        ServerFrame.CodeSessions list => OnList(list),
        ServerFrame.PermissionResolved resolved => this with { Permissions = PermissionList.Where(request => request.Id != resolved.RequestId).ToList() },
        ServerFrame.QuestionResolved resolved when QuestionList.Any(request => request.Id == resolved.RequestId) => this with { Questions = QuestionList.Where(request => request.Id != resolved.RequestId).ToList() },
        ServerFrame.Error error => OnError(error),
        ServerFrame.Welcome welcome => this with
        {
            Questions = (welcome.PendingQuestions ?? []).Where(request => request.CodeId == SessionId).ToList(),
            // A new connection starts from what the core says is open; the turn that was streaming is the core's now.
            // Another session's question is not drawn here; one that belongs to no chat or session (background work) is.
            Permissions = welcome.PendingPermissions.Where(request => request.ChatId is null && (request.CodeId is null || request.CodeId == SessionId)).DistinctBy(request => request.Id).ToList(),
        },
        _ => this,
    };

    private CodeTimeline OnHistory(ServerFrame.CodeHistory frame)
    {
        if (frame.BeforeId is not null) return this with { Messages = Merge(frame.Messages, MessageList), HasMore = frame.HasMore };
        return this with
        {
            Session = frame.Session,
            Messages = frame.Messages,
            HasMore = frame.HasMore,
            Loaded = true,
            Gone = false,
            Busy = frame.Session.Running,
            // A question asked while another session was on screen comes back with the history.
            Questions = frame.PendingQuestions ?? [],
            // So does a permission question; what the welcome listed as background work stays.
            Permissions = frame.PendingPermissions is { } open
                ? [.. PermissionList.Where(request => request.CodeId is null && open.All(entry => entry.Id != request.Id)), .. open]
                : PermissionList,
            // Reopening a session mid-turn keeps what streamed so far; a finished one starts clean.
            Live = frame.Session.Running ? LiveList : [],
            Pending = PendingList.Where(sent => !ChatTimeline.ConfirmedBy(frame.Messages, sent)).ToList(),
        };
    }

    private CodeTimeline OnTurnMessages(ServerFrame.CodeTurnMessages turn)
    {
        // A failed turn is stored as a message too, so the same words must not stay on as a notice.
        var said = turn.Messages.Select(message => Failures.Stored(message.Text) ?? message.Text).Where(text => text.Length > 0).ToHashSet(StringComparer.Ordinal);
        return this with
        {
            Messages = Merge(MessageList, turn.Messages),
            Live = [],
            Notices = NoticeList.Where(notice => !notice.Bad || !said.Contains(notice.Text)).ToList(),
        };
    }

    private CodeTimeline OnList(ServerFrame.CodeSessions list)
    {
        var mine = list.List.FirstOrDefault(entry => entry.Id == SessionId);
        if (mine is null) return Loaded || Session is not null ? this with { Gone = true, Busy = false } : this;
        return this with { Session = mine, Busy = mine.Running, Gone = false };
    }

    private CodeTimeline OnError(ServerFrame.Error error)
    {
        if (error.ClientId is not null && PendingList.Any(sent => sent.ClientId == error.ClientId))
            return this with { Pending = PendingList.Select(sent => sent.ClientId == error.ClientId ? sent with { Failed = Describe(error) } : sent).ToList() };
        // "Still working" and the like come back without the client id: the newest message waiting is the one refused.
        if (error.RequestType == "code-send" && PendingList.Select((sent, index) => (sent, index)).LastOrDefault(pair => pair.sent.Failed is null) is { sent: not null, index: var at })
            return this with { Pending = PendingList.Select((sent, index) => index == at ? sent with { Failed = Describe(error) } : sent).ToList() };
        if (error.CodeId == SessionId) return this with { Notices = [.. NoticeList, new CodeLine.Notice(Describe(error), true)] };
        return this;
    }

    private static string Describe(ServerFrame.Error error) => error.Code is null ? error.Message : Failures.Said(error.Code, error.Message);

    private CodeTimeline Apply(AgentEvent agentEvent)
    {
        switch (agentEvent)
        {
            case AgentEvent.RunStart:
                return this with { Busy = true };
            case AgentEvent.TextDelta delta:
            {
                var live = LiveList.ToList();
                if (live.Count > 0 && live[^1] is CodeLine.Reply last) live[^1] = new CodeLine.Reply(last.Text + delta.Text);
                else live.Add(new CodeLine.Reply(delta.Text));
                return this with { Live = live };
            }
            case AgentEvent.ToolCall call:
                return this with { Live = [.. LiveList, new CodeLine.Command(call.Id, call.Name, CommandOf(call.Name, call.Input), Diff: CodeDiff.Of(call.Name, call.Input), Todos: CodeTodos.Read(call.Name, call.Input))] };
            case AgentEvent.ToolResult result:
                return this with
                {
                    Live = LiveList.Select(line => line is CodeLine.Command command && command.Id == result.CallId
                        ? command with { Ok = result.Ok, Output = Clip(result.Output) }
                        : line).ToList(),
                };
            case AgentEvent.Question asked:
                return this with { Questions = QuestionList.Concat([asked.Request]).DistinctBy(entry => entry.Id).ToList() };
            case AgentEvent.Permission permission:
                return this with { Permissions = AddPermission(permission.Request) };
            case AgentEvent.PermissionDecision decision:
                return this with { Permissions = PermissionList.Where(request => request.Id != decision.RequestId).ToList() };
            case AgentEvent.Activity { Event: AgentEvent.Permission inner }:
                return this with { Permissions = AddPermission(inner.Request) };
            case AgentEvent.Activity { Event: AgentEvent.PermissionDecision inner }:
                return this with { Permissions = PermissionList.Where(request => request.Id != inner.RequestId).ToList() };
            case AgentEvent.RunFinish finish:
            {
                var live = LiveList.ToList();
                // The final text replaces what streamed in.
                if (finish.Text.Length > 0)
                {
                    var lastReply = live.FindLastIndex(line => line is CodeLine.Reply);
                    if (lastReply >= 0) live[lastReply] = new CodeLine.Reply(finish.Text);
                    else live.Add(new CodeLine.Reply(finish.Text));
                }
                var notice = finish.Reason switch
                {
                    "error" => new CodeLine.Notice(Failures.Said(finish.ErrorCode, finish.Error), true),
                    "aborted" => new CodeLine.Notice(Loc.T("chat.stopped_on_request"), false),
                    "max_rounds" => new CodeLine.Notice(Loc.T("chat.reached_the_round_limit"), false),
                    "max_tokens" => new CodeLine.Notice(Loc.T("chat.reached_the_token_budget"), false),
                    "trace_budget" => new CodeLine.Notice(Loc.T("chat.used_up_this_turns_budget"), false),
                    "stop" or "handoff" or "" => null,
                    _ => new CodeLine.Notice($"{Loc.T("chat.stopped")}: {finish.Reason}", true),
                };
                return this with { Live = live, Busy = false, Notices = notice is null ? NoticeList : [.. NoticeList, notice] };
            }
            default:
                return this;
        }
    }

    private IReadOnlyList<PermissionRequest> AddPermission(PermissionRequest request) =>
        PermissionList.Concat([request]).DistinctBy(entry => entry.Id).ToList();
}
