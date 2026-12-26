using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.ViewModels;

/// <summary>One row of the conversation, ready to show. Equal rows are not redrawn.</summary>
public abstract record ChatItem(string Key);

public sealed record FileItem(string Name, string Mime, string Kind, string Path, string Caption, bool Gone, long Size);

public sealed record MessageItem(
    string Key,
    long Id,
    bool IsUser,
    string Who,
    string Text,
    string? Mood,
    IReadOnlyList<FileItem> Files,
    string Tools,
    string Time,
    ApprovalView? Approval,
    /// <summary>"who: text" of the message this one answers.</summary>
    string? Quote = null,
    /// <summary>"↪ ส่งต่อจาก …" when it was forwarded.</summary>
    string? Forwarded = null,
    IReadOnlyList<string>? Reactions = null,
    bool Pinned = false,
    /// <summary>Components the agent showed with this step (a product comparison).</summary>
    IReadOnlyList<CardView>? Cards = null,
    /// <summary>"วันนี้", "เมื่อวาน" or a date, on the first message of a day.</summary>
    string? Day = null,
    /// <summary>The message <see cref="Quote"/> shows.</summary>
    long? QuoteId = null,
    /// <summary>Whose face and first letter stand beside the name (a group, or an agent that is a guest here).</summary>
    string? Face = null,
    string? FaceLetter = null,
    /// <summary>"ตอบ X" when an agent answers the agent before it.</summary>
    string? Answers = null,
    /// <summary>The newest answer of the newest session: it can be asked for again.</summary>
    bool CanRegenerate = false,
    /// <summary>Stored tool calls with what they were given and returned; empty for an old core.</summary>
    IReadOnlyList<ToolRow>? ToolRows = null,
    /// <summary>Not an answer: the turn failed, and the text says why.</summary>
    bool Failed = false) : ChatItem(Key)
{
    public bool CanTryAgain => Failed && CanRegenerate;
    public bool HasDay => Day is not null;
    public bool HasFace => FaceLetter is not null;
    public bool HasAnswers => Answers is not null;
    public string FaceText => FaceLetter ?? "";
    /// <summary>Models often send only a line break before they call a tool: that is no text, and drew an empty bubble.</summary>
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
    public bool HasTools => Tools.Length > 0;
    public IReadOnlyList<ToolRow> ToolRowList => ToolRows ?? [];
    public bool HasToolRows => ToolRowList.Count > 0;
    /// <summary>The one caption line is for an old core, which sends no input or output to open.</summary>
    public bool HasToolsCaption => HasTools && !HasToolRows;
    public bool HasFiles => Files.Count > 0;
    public IReadOnlyList<CardView> CardList => Cards ?? [];
    public bool HasCards => CardList.Count > 0;
    public bool HasApproval => Approval is not null;
    public bool WaitsForApproval => Approval is { Status: "pending" };
    public bool HasQuote => Quote is not null;
    public bool HasForwarded => Forwarded is not null;
    public IReadOnlyList<string> ReactionList => Reactions ?? [];
    public bool HasMarks => ReactionList.Count > 0 || Pinned;
    public bool Loved => ReactionList.Contains(ChatViewModel.Love);
    /// <summary>What a screen reader says for the row (a list item's name is its ToString).</summary>
    public override string ToString() =>
        $"{Who}: {(HasText ? Text : string.Join(", ", Files.Select(file => file.Name)))}{(WaitsForApproval ? $" — {Loc.T("chat.waiting_for_approval")}" : "")} {Time}".Trim();
    public bool Equals(MessageItem? other) =>
        other is not null && Key == other.Key && Text == other.Text && Who == other.Who && Mood == other.Mood && Tools == other.Tools && Time == other.Time
        && Approval == other.Approval && Files.SequenceEqual(other.Files) && Quote == other.Quote && Forwarded == other.Forwarded
        && Pinned == other.Pinned && ReactionList.SequenceEqual(other.ReactionList) && CardList.SequenceEqual(other.CardList)
        && ToolRowList.SequenceEqual(other.ToolRowList)
        && Day == other.Day && QuoteId == other.QuoteId && Face == other.Face && FaceLetter == other.FaceLetter && Answers == other.Answers && CanRegenerate == other.CanRegenerate;
    public override int GetHashCode() => HashCode.Combine(Key, Text);
}

/// <summary>A task card (feature-inventory #10): goal, status, steps, plan / receipt, and its buttons.</summary>
public sealed record TaskItem(string Key, string Id, string Goal, string StatusLabel, string Steps, string Summary, bool CanPause, bool CanResume, bool CanCancel, bool CanUndo) : ChatItem(Key)
{
    public bool HasSteps => Steps.Length > 0;
    public bool HasSummary => Summary.Length > 0;
    public override string ToString() => $"{Goal} — {StatusLabel}";
}

/// <summary>The message the next one answers, shown above the composer.</summary>
public sealed record ReplyTarget(long Id, string Who, string Text);

/// <summary>
/// Where a file being attached belongs: the chat that was open when the person chose it, and which sign-in that
/// was (<see cref="ChatViewModel.Target"/>). Taken before any wait — the person may be elsewhere afterwards.
/// </summary>
public readonly record struct AttachTarget(long ChatId, int SignIn);

public sealed record PendingItem(string Key, string Text, string Files, string Status, bool Failed) : ChatItem(Key)
{
    public bool HasFailed => Failed;
    public string ClientId => Key["p:".Length..];
    public override string ToString() => $"{Loc.T("common.you")}: {(Text.Length > 0 ? Text : Files)} — {Status}";
}

/// <summary>A tool row in a streaming answer: name, what it was given, and ✓ / ✗ when done.</summary>
/// <param name="Arg">The one-line preview the timeline keeps.</param>
/// <param name="Input">The whole input, when this window saw the tool call; empty for a row rebuilt from the core's live view.</param>
public sealed record ToolRow(string Name, string Arg, string? Risk, bool? Ok, string Output, string Id = "", string Input = "")
{
    /// <summary>A plan or to-do list is there to be read while the work runs, also with "show prompt" off.</summary>
    public bool IsChecklist => Name is "todo_write" or "todo_read" or "plan_set" or "plan_read";
    public string Mark => Ok switch { true => "✓", false => "✗", null => "…" };
    /// <summary>What opening the row shows as its input: the whole input when there is one, else the preview.</summary>
    public string WholeInput => Input.Length > 0 ? Input : Arg;
    public bool HasInput => WholeInput.Length > 0;
    /// <summary>No result yet: the output half says the tool is still running.</summary>
    public bool Running => Ok is null;
    /// <summary>
    /// The rows a stored message draws from its tools: an old core sends only a summary, so nothing to
    /// open and the message keeps its caption line instead.
    /// </summary>
    public static IReadOnlyList<ToolRow> RowsOf(IReadOnlyList<ToolSummary> tools)
    {
        var rows = tools
            .Select(tool => new ToolRow(
                tool.Name,
                tool.Summary,
                null,
                tool.Ok,
                tool.Output,
                tool.Id,
                tool.Input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : tool.Input.ToString()))
            .ToList();
        return rows.Any(row => row.Id.Length > 0 || row.Input.Length > 0 || row.Output.Length > 0 || row.Ok is not null) ? rows : [];
    }
}

/// <summary>The words of a streaming answer: they change in place, so the bubble's text control is kept, not built again.</summary>
public sealed class LiveText : ObservableObject
{
    private string text;

    public LiveText(string text = "") => this.text = text;

    public string Text
    {
        get => text;
        set => SetProperty(ref text, value);
    }
}

/// <summary>
/// The thinking line of a streaming answer. It changes in place (the seconds tick, the reasoning
/// grows), so the chat is not rebuilt for it: only the text blocks bound to it change.
/// </summary>
public sealed class ThinkingRow : ObservableObject
{
    private string label = "";
    private string text = "";
    private string quiet = "";
    private bool expanded;
    private bool running;
    private bool waiting;
    private bool done;

    /// <summary>"Eva is thinking… 12 s" while thinking, "Thought for 16 s · 2 steps" after; empty = no line.</summary>
    public string Label
    {
        get => label;
        set
        {
            if (SetProperty(ref label, value)) OnPropertyChanged(nameof(HasLabel));
        }
    }

    public bool HasLabel => Label.Length > 0;

    /// <summary>The reasoning text, readable when the line is expanded (a core that joined late sends none).</summary>
    public string Text
    {
        get => text;
        set
        {
            if (SetProperty(ref text, value)) OnPropertyChanged(nameof(HasText));
        }
    }

    public bool HasText => Text.Length > 0;

    /// <summary>The silence watch: "ไม่ได้ยินอะไรเลย 34 วิ" while a busy chat hears nothing.</summary>
    public string Quiet
    {
        get => quiet;
        set
        {
            if (SetProperty(ref quiet, value)) OnPropertyChanged(nameof(HasQuiet));
        }
    }

    public bool HasQuiet => Quiet.Length > 0;

    public bool Expanded
    {
        get => expanded;
        set
        {
            if (!SetProperty(ref expanded, value)) return;
            OnPropertyChanged(nameof(ShowsText));
            OnPropertyChanged(nameof(Chevron));
        }
    }

    /// <summary>The reasoning is open: the person clicked the line.</summary>
    public bool ShowsText => Expanded && HasText;

    public string Chevron => Expanded ? "\uE70E" : "\uE70D";

    /// <summary>Thinking right now (new reasoning can still be opened).</summary>
    public bool Running
    {
        get => running;
        set => SetProperty(ref running, value);
    }

    /// <summary>Something is still going on: the pill's spinner turns and its label shimmers.</summary>
    public bool Waiting
    {
        get => waiting;
        set => SetProperty(ref waiting, value);
    }

    /// <summary>The thinking stretch is over: the pill's spinner became a check.</summary>
    public bool Done
    {
        get => done;
        set => SetProperty(ref done, value);
    }

    public void Toggle() => Expanded = !Expanded;

    /// <summary>Folds one phase of the reply in (the same words are not raised again).</summary>
    public void Show(ThinkingPhase phase, LiveThinking? thinking)
    {
        Label = phase.Text;
        Waiting = phase.Waiting;
        Done = phase.Done;
        Text = thinking?.Text ?? "";
        // The answer began: the line becomes a collapsed header.
        if (thinking is not { Running: true } && Running) Expanded = false;
        Running = thinking is { Running: true };
    }
}

public sealed record LiveItem : ChatItem
{
    private readonly List<object> visual = [];

    public LiveItem(string key, string who, IReadOnlyList<object> parts, string? helper, bool finished, int version, bool thinking = false) : base(key)
    {
        Who = who;
        Helper = helper;
        Finished = finished;
        Version = version;
        // Working with nothing to show yet: a reasoning stretch, or only the (still empty) thinking line.
        Thinking = !finished && (thinking || parts.All(part => part is ThinkingRow));
        foreach (var part in parts) visual.Add(part is string text ? new LiveText(text) : part);
    }

    public string Who { get; }
    public string? Helper { get; }
    public bool Finished { get; }
    /// <summary>Only tells renders apart: it goes up without the row itself changing.</summary>
    public int Version { get; }
    /// <summary>What the bubble draws, in order: a <see cref="LiveText"/> for each run of words (it changes in place), tool rows, files and cards.</summary>
    public IReadOnlyList<object> Visual => visual;
    /// <summary>The same parts with the words as plain strings (the stage and the tests read them so).</summary>
    public IReadOnlyList<object> Parts => visual.Select(part => part is LiveText text ? (object)text.Text : part).ToList();
    /// <summary>The model is working and nothing is on screen yet (the ring spins).</summary>
    public bool Thinking { get; }
    public override string ToString() => $"{Who}: {(Thinking ? Loc.T("common.replying") : string.Join(" ", Parts.OfType<string>()))}";

    /// <summary>Whether drawing the bubble again is only its words grown: the same parts in the same order, the same tools and files.</summary>
    public bool GrewOnly(IReadOnlyList<object> parts, string who, string? helper, bool finished)
    {
        if (finished != Finished || who != Who || helper != Helper || parts.Count != visual.Count) return false;
        for (var i = 0; i < parts.Count; i++)
        {
            if (visual[i] is LiveText)
            {
                if (parts[i] is not string) return false;
            }
            else if (!Equals(visual[i], parts[i])) return false;
        }
        return true;
    }

    /// <summary>Shows the same parts again with new words: the row's structure is not touched.</summary>
    public void ShowText(IReadOnlyList<object> parts)
    {
        for (var i = 0; i < visual.Count; i++)
        {
            if (visual[i] is LiveText text) text.Text = (string)parts[i];
        }
    }
}

public sealed record NoteItem(string Key, string Text, bool Bad, bool Detail = false) : ChatItem(Key)
{
    public override string ToString() => Text;
}

/// <summary>The agent's questions, answered on the card. The draft is the same object while the question is open.</summary>
public sealed record QuestionItem(string Key, QuestionDraft Draft, string Who) : ChatItem(Key);

public sealed record PermissionItem(string Key, PermissionRequest Request, string Who, string DetailText) : ChatItem(Key)
{
    /// <summary>The line under the question. The coding tools say it all in the question; their input is not repeated raw.</summary>
    public static string DetailOf(PermissionRequest request) =>
        request.Tool.StartsWith("code_", StringComparison.Ordinal) ? "" : $"{request.Tool} ({request.Risk}) {ChatTimeline.PreviewOf(request.Input)}";

    public bool CanGrant => !Request.NoGrant && !IsEmail;
    /// <summary>Sending mail is confirmed from the draft, not from the tool's summary line.</summary>
    public bool IsEmail => MailConfirmation.IsEmail(Request.Tool);
    /// <summary>The coding questions are sentences already; every other tool is said in a person's words.</summary>
    private bool SaysItAll => Request.Tool.StartsWith("code_", StringComparison.Ordinal) && Request.Summary.Length > 0;
    public string Title => IsEmail ? Loc.T("chat.confirm_send_mail") : SaysItAll ? Request.Summary : PermissionWords.Asks(Request.Tool);
    /// <summary>What exactly: the file, the command, the page. Never folded away.</summary>
    public string Detail => IsEmail ? $"{Loc.T("chat.mail_subject")}: {MailSubject}" : SaysItAll ? "" : Request.Summary;
    public bool HasDetail => Detail.Length > 0;
    /// <summary>The tool's name and its raw input, for somebody who wants to look closer.</summary>
    public string Raw => IsEmail ? "" : DetailText;
    public bool HasRaw => Raw.Length > 0;
    public string MailTo => IsEmail ? $"{Loc.T("chat.mail_to")}: {MailConfirmation.Text(Request.Input, "to", "toRecipients", "recipient")}" : "";
    public string MailSubject => IsEmail ? MailConfirmation.Text(Request.Input, "subject") : "";
    public string MailBody => IsEmail ? $"{Loc.T("chat.mail_body")}: {MailConfirmation.Text(Request.Input, "body", "message", "text")}" : "";
    public string MailAttachments => IsEmail ? MailConfirmation.Attachments(Request.Input) is { Length: > 0 } names ? $"{Loc.T("chat.mail_attachments", ("list", names))}" : "" : "";
    public string AllowLabel => IsEmail ? Loc.T("chat.confirm_send") : Loc.T("common.allow_once");
    public string DenyLabel => IsEmail ? Loc.T("chat.cancel_send") : Loc.T("common.deny");
    public override string ToString() => $"{Who}: {Title}";
}

/// <summary>
/// One open chat: the timeline (Chat/ChatTimeline.cs) folded from the socket's frames, turned into rows,
/// and what the person does there — send, stop, older messages, answer permission cards, approve.
/// </summary>
public sealed partial class ChatViewModel : ObservableObject
{
    public const string Love = "❤️";
    /// <summary>The quick reactions of the web's picker (feature-chat.js).</summary>
    public static readonly IReadOnlyList<string> QuickReactions = ["❤️", "👍", "😂", "😮", "😢", "🙏"];
    /// <summary>How many pages back a jump to a message may load before it gives up.</summary>
    private const int JumpPages = 10;

    private readonly MimiSession session;
    private ChatTimeline timeline = new(0);
    private int sent;
    private int liveVersion;
    /// <summary>At most one streamed drawing per this interval: about thirty a second, as a screen can show.</summary>
    private static readonly TimeSpan StreamEvery = TimeSpan.FromMilliseconds(33);
    /// <summary>Streamed words not drawn yet: the deltas of one UI turn are folded into one update.</summary>
    private readonly StringBuilder pendingText = new();
    /// <summary>The model's thinking not drawn yet, merged the same way as text (never mixed with it).</summary>
    private readonly StringBuilder pendingReasoning = new();
    /// <summary>What the waiting words are: text and thinking are drawn in order, never merged together.</summary>
    private bool pendingIsReasoning;
    private long pendingChat;
    private long pendingSession;
    private string pendingAgent = "";
    /// <summary>A drawing of the waiting words is already queued (next turn, or after the interval).</summary>
    private bool flushScheduled;
    /// <summary>The last drawing is still within its interval: what arrives now waits for its timer.</summary>
    private bool holding;
    /// <summary>Goes up with every drawing or reset: the timer of an older drawing then does nothing.</summary>
    private int drawId;
    private long? jumpTo;
    private int jumpPages;
    private bool jumpWaiting;
    private int pinIndex;
    /// <summary>What <see cref="Visible"/> was last told.</summary>
    private bool onScreen;
    /// <summary>What was being written in the chats that are not open, by chat id. Kept in memory only.</summary>
    private readonly Dictionary<long, Unsent> unsent = [];
    /// <summary>Goes up with every sign-out: chat ids of two accounts are the same numbers.</summary>
    private int signIn;
    private int uploads;
    /// <summary>"Retrying n/max" per clientId, from the outbox (the pending row shows it).</summary>
    private readonly Dictionary<string, string> retryNotes = [];
    /// <summary>A send that should stop the turn it was typed over, once it is really out (clientId → the turn then).</summary>
    private readonly Dictionary<string, int> abortAfterSend = [];
    /// <summary>True while <see cref="Deliver"/> is inside <c>session.Send</c>: an inline "sent" then must wait until Send returns, so the chat-send is written before the abort (B1).</summary>
    private bool delivering;
    /// <summary>Stops armed for an insert whose "sent" arrived inline inside its own Send: fired by <see cref="Deliver"/> as soon as that Send returns (clientId → the turn then).</summary>
    private readonly Dictionary<string, int> deferredAbort = [];
    /// <summary>
    /// Goes up when a turn of this chat ends (run-finish, or busy-done without one): an old "stop" must
    /// not hit a new turn. A run-start does not count — on a slow link the running turn's own run-start
    /// can arrive after the person already asked to stop it, and that stop is still for this turn (B1).
    /// </summary>
    private int turnSeq;
    /// <summary>The chat the "stopping" line belongs to (a switch of chat must not show it there).</summary>
    private long stoppingChat;
    /// <summary>
    /// Whether this core answers <c>cancel-send</c> (§9.8): null until it shows, false after an
    /// <c>E-PROTOCOL</c> refusal (a core from before WP2), asked again after every <c>welcome</c>.
    /// </summary>
    private bool? coreCancels;
    /// <summary>A stop sent as <c>cancel-send</c> of the running turn: the turn it meant, for the <c>abort</c> fallback of an old core.</summary>
    private (int Turn, string ClientId)? stopMeant;
    /// <summary>The insert whose own frame carries the stop of <see cref="stopMeant"/>: no frame out, no stop.</summary>
    private string? stopCarrier;
    /// <summary>The words the last cancel put back in the box: Esc still stops while they sit there untouched.</summary>
    private string takenBack = "";

    /// <summary>The clock behind the thinking counter (a test replaces it with its fake one).</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>The thinking / preparing / silence line of the live bubble; it changes in place.</summary>
    private readonly ThinkingRow hint = new();
    /// <summary>Seconds without any frame for the open chat, counted while a turn runs (the silence watch).</summary>
    private int quietSeconds;
    /// <summary>After this long with nothing at all, the live bubble says so and offers Stop.</summary>
    internal const int QuietAfterSeconds = 30;
    /// <summary>The one-second timer is running (a turn is busy).</summary>
    private bool ticking;
    /// <summary>Goes up with every start or stop: an old timer then does nothing.</summary>
    private int tickId;

    private sealed record Unsent(string Draft, IReadOnlyList<AttachmentView> Staged, ReplyTarget? Replying, IReadOnlyList<PendingMessage> Pending);

    public ChatViewModel(MimiSession session)
    {
        this.session = session;
        session.Frame += OnFrame;
        session.Raw += OnQueueFrame;
        session.OutboxChanged += OnOutbox;
        session.UiChanged += ApplyRetrySetting;
        ApplyRetrySetting();
        session.StateChanged += state =>
        {
            // Back online: catch up with what happened while the socket was gone (realtime.md 7.3).
            if (state is Net.SocketState.Online && ChatId != 0) Reopen();
            OnPropertyChanged(nameof(Online));
        };
    }

    /// <summary>How many times a send is tried again (5–10), from the shared screen settings.</summary>
    private void ApplyRetrySetting()
    {
        if (int.TryParse(session.UiValue("mimi.sendRetries"), out var tries)) session.Socket.Outbox.MaxTries = tries;
    }

    /// <summary>What the outbox says about a send: a retry line, or the failure that shows the buttons.</summary>
    private void OnOutbox(OutboxEntry entry)
    {
        switch (entry.State)
        {
            case OutboxState.Sent or OutboxState.Acked when abortAfterSend.TryGetValue(entry.ClientId, out var turn):
                if (entry.State == OutboxState.Sent && delivering)
                {
                    // Inside the insert's own Send (a dispatcher that runs posts inline on the UI
                    // thread): the outbox says "sent" a moment before PumpOutbox writes the frame.
                    // Hold the stop until Deliver's Send has returned, so chat-send goes out first (B1).
                    // Moved, not copied: a later "still moving" word for the same send must not fire it again.
                    deferredAbort[entry.ClientId] = turn;
                    abortAfterSend.Remove(entry.ClientId);
                }
                else
                {
                    abortAfterSend.Remove(entry.ClientId);
                    // The inserted message is out: the turn it was typed over can be stopped now.
                    AbortTurn(turn);
                }
                break;
            case OutboxState.Failed when abortAfterSend.Remove(entry.ClientId):
                // The insert never got out: the old turn keeps going, so no "stopping" either.
                NoStopLeft();
                break;
            case OutboxState.Cancelled:
                abortAfterSend.Remove(entry.ClientId);
                deferredAbort.Remove(entry.ClientId);
                break;
            case OutboxState.Failed when stopCarrier == entry.ClientId:
                DropCarriedStop(entry.ClientId);
                break;
        }
        switch (entry.State)
        {
            case OutboxState.Sent or OutboxState.Queued when entry.Tries > 1:
                var max = session.Socket.Outbox.MaxTries;
                retryNotes[entry.ClientId] = Loc.T("chat.retrying_send", ("n", Math.Min(entry.Tries - 1, max)), ("max", max));
                break;
            case OutboxState.Failed:
                retryNotes.Remove(entry.ClientId);
                if (timeline.PendingList.FirstOrDefault(pending => pending.ClientId == entry.ClientId) is { } waiting)
                {
                    timeline = timeline.ReplacePending(entry.ClientId, waiting with
                    {
                        Failed = entry.Error ?? Loc.T("chat.send_failed_after_retries", ("n", session.Socket.Outbox.MaxTries)),
                    });
                }
                break;
            default:
                retryNotes.Remove(entry.ClientId);
                break;
        }
        Render(timeline);
    }

    /// <summary>Pending rows opened later still show what the outbox knows (retrying, failed).</summary>
    private ChatTimeline WithOutbox(ChatTimeline shape)
    {
        var max = session.Socket.Outbox.MaxTries;
        foreach (var pending in shape.PendingList)
        {
            if (!session.Socket.Outbox.TryGet(pending.ClientId, out var entry)) continue;
            if (entry.State == OutboxState.Failed)
            {
                shape = shape.ReplacePending(pending.ClientId, pending with { Failed = entry.Error ?? Loc.T("chat.send_failed_after_retries", ("n", max)) });
            }
            else if (entry.Waiting && entry.Tries > 1)
            {
                retryNotes[pending.ClientId] = Loc.T("chat.retrying_send", ("n", Math.Min(entry.Tries - 1, max)), ("max", max));
            }
        }
        return shape;
    }

    // ---------- the server's turn queue (kept across restarts of the server) ----------

    private readonly TurnQueueBoard turnQueue = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueue))]
    private string queueText = "";

    [ObservableProperty]
    private bool queueCanPause;

    [ObservableProperty]
    private bool queueCanResume;

    public bool HasQueue => QueueText.Length > 0;
    /// <summary>Resuming would send a message the chat already shows: the screen asks first.</summary>
    public bool QueueResendsShown { get; private set; }
    public IReadOnlyList<QueuedMessage> QueuedMessages => turnQueue.For(ChatId);

    public void PauseQueue()
    {
        if (ChatId != 0) session.Send(ClientFrames.Json("queue-pause", new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId }));
    }

    /// <summary>Starts every stopped message of this chat again, or only <paramref name="id"/>.</summary>
    public void ResumeQueue(long? id = null)
    {
        if (ChatId == 0) return;
        var body = new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId };
        if (id is { } one) body["id"] = one;
        session.Send(ClientFrames.Json("queue-resume", body));
    }

    public void CancelQueued(long id) => session.Send(ClientFrames.Json("queue-cancel", new System.Text.Json.Nodes.JsonObject { ["id"] = id }));

    private void OnQueueFrame(string type, System.Text.Json.JsonElement json)
    {
        if (type == "welcome")
        {
            // The server sends the queue again after this when something is stopped in it.
            turnQueue.Clear();
            ShowQueue();
            return;
        }
        if (type == "chat-cancelled")
        {
            // WP2: the core confirmed a cancel-send (dropped / aborted / unknown).
            var chatId = json.TryGetProperty("chatId", out var chat) && chat.ValueKind == System.Text.Json.JsonValueKind.Number ? chat.GetInt64() : 0;
            if (chatId != ChatId) return;
            var clientId = json.TryGetProperty("clientId", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String ? id.GetString() ?? "" : "";
            coreCancels = true;
            retryNotes.Remove(clientId);
            // "aborted": run-finish follows and ends the stop; dropped / unknown: nothing runs for it.
            var state = json.TryGetProperty("state", out var said) && said.ValueKind == System.Text.Json.JsonValueKind.String ? said.GetString() : null;
            if (state == "aborted" && timeline.Busy) return;
            if (stopMeant is { } meant && meant.ClientId == clientId && state != "aborted")
            {
                stopMeant = null;
                // The stop named a message the core does not see running (the turn belongs to no client
                // message, or the guess was another one): the same turn, if it still runs, gets the abort.
                if (ShouldAbort(meant.Turn, turnSeq, timeline.Busy))
                {
                    session.Send(ClientFrames.Abort(ChatId), priority: true);
                    return;
                }
            }
            else if (stopMeant is { } other && other.ClientId != clientId)
            {
                // The answer to a pending row's cancel: the stop of the turn is still on its way.
                return;
            }
            stopMeant = null;
            Stopping = false;
            stoppingChat = 0;
            return;
        }
        if (type != "queue") return;
        var dropped = turnQueue.Apply(json).Where(item => item.ChatId == ChatId && item.ClientId is not null).Select(item => item.ClientId!).ToHashSet();
        if (dropped.Count > 0)
        {
            foreach (var clientId in dropped) session.Socket.Outbox.Cancel(clientId);
            var before = timeline;
            timeline = timeline.DropPending(dropped);
            if (!ReferenceEquals(before, timeline)) Render(before);
        }
        ShowQueue();
    }

    private void ShowQueue()
    {
        var summary = turnQueue.Summary(ChatId);
        QueueCanPause = summary.CanPause;
        QueueCanResume = summary.CanResume;
        QueueResendsShown = summary.ResendsShown;
        QueueText = summary.Text;
    }

    public ObservableCollection<ChatItem> Items { get; } = [];
    public ObservableCollection<AttachmentView> Staged { get; } = [];

    [ObservableProperty]
    private long chatId;

    [ObservableProperty]
    private string title = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private string draft = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(HasStatus))]
    private bool busy;

    /// <summary>A stop was asked and not confirmed yet: the screen says "stopping" at once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(HasStatus))]
    private bool stopping;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(HasStatus))]
    private bool transcribing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(HasStatus))]
    private bool viewing;

    [ObservableProperty]
    private bool hasMore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool uploading;

    [ObservableProperty]
    private string error = "";

    /// <summary>A line that is not an error: "forwarded", files put back by a rewind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInfo))]
    private string info = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReply), nameof(ReplyLabel))]
    private ReplyTarget? replying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPins), nameof(ManyPins), nameof(PinLabel), nameof(PinText))]
    private IReadOnlyList<PinView> pins = [];

    [ObservableProperty]
    private bool olderSession;

    /// <summary>The room on screen is a side room: its bar (finish and report / back to the main room) shows.</summary>
    [ObservableProperty]
    private bool sideSession;

    /// <summary>The room on screen is an older main room (not the latest, and not a side room): its bar shows.</summary>
    [ObservableProperty]
    private bool olderRoom;

    public bool HasInfo => Info.Length > 0;
    public bool HasReply => Replying is not null;
    public string ReplyLabel => Replying is { } reply ? $"{Loc.T("chat.reply")} {reply.Who}: {(reply.Text.Length > 0 ? MessageFormat.Preview(reply.Text, 120) : Loc.T("chat.file"))}" : "";
    public bool HasPins => Pins.Count > 0;
    public bool ManyPins => Pins.Count > 1;
    public string PinLabel => Pins.Count > 1 ? $"📌 {Loc.T("chat.pin")} {Math.Min(pinIndex, Pins.Count - 1) + 1}/{Pins.Count}" : $"📌 {Loc.T("chat.pin")}";
    public string PinText => Pins.Count == 0 ? "" : PinPreview(Pins[Math.Min(pinIndex, Pins.Count - 1)]);

    public string PinPreview(PinView pin) =>
        $"{(pin.Role == "user" ? Loc.T("common.you") : session.AgentName(pin.Agent))}: {(pin.Text.Length > 0 ? MessageFormat.Preview(Speech.Parse(pin.Text).Text, 120) : Loc.T("chat.file"))}";

    /// <summary>The other chats a message can be forwarded to.</summary>
    public IReadOnlyList<(long Id, string Title)> ForwardTargets =>
        session.Chats.Where(chat => chat.Id != ChatId).Select(chat => (chat.Id, session.ChatTitle(chat))).ToList();

    public bool Online => session.State is Net.SocketState.Online;
    public bool CanSend => !Uploading && (Draft.Trim().Length > 0 || Staged.Count > 0);

    /// <summary>Puts a suggested request in an empty message box; false when the person has something there.</summary>
    public bool Suggest(string text)
    {
        if (Draft.Trim().Length > 0 && Draft != text) return false;
        Draft = text;
        return true;
    }
    // app.js (chat header): the answer line while it streams, beside the slow-link rate when both are true.
    public string Status
    {
        get
        {
            var looks = new List<string>();
            // "Stopping…" leads: on a slow link it is exactly the line the person waits to see.
            if (Stopping && stoppingChat == ChatId) looks.Add(Loc.T("chat.stopping"));
            if (Viewing) looks.Add(Loc.T("chat.looking_at_the_pictures"));
            if (Transcribing) looks.Add(Loc.T("chat.transcribing"));
            if (looks.Count > 0) return string.Join(" · ", looks);
            return Busy ? Answering() : "";
        }
    }

    /// <summary>The line that says who is answering, or what the answer is doing (handoff, sub-agent).</summary>
    private string Answering()
    {
        if (timeline.HandoffTo is { } to)
        {
            return $"{session.AgentName(timeline.HandoffFrom ?? to)} {Loc.T("chat.is_handing_to")} {session.AgentName(to)}…";
        }
        if (timeline.SubAgent is { } sub && timeline.Live is { } main)
        {
            return $"{session.AgentName(main.Agent)} → {session.AgentName(sub)} {Loc.T("chat.is_working")}";
        }
        // The thinking pill in the bubble says what the reply waits for; the header only says who answers.
        return timeline.Live is { Finished: false } live ? $"{session.AgentName(live.Agent)} {Loc.T("common.replying")}" : Loc.T("common.replying");
    }
    public bool HasStatus => Status.Length > 0;
    /// <summary>A message of this chat is still waiting to reach the core (WP2b's cancel is about it).</summary>
    public bool HasPending => timeline.RoomPending.Count > 0;
    /// <summary>The stop button shows while a turn runs or a message still waits (WP2b).</summary>
    public bool CanStop => Busy || HasPending;
    public ChatTimeline Timeline => timeline;

    /// <summary>"sent", "done" or "permission": the app plays its chat sounds (media.md 6).</summary>
    public event Action<string>? Sound;
    /// <summary>New rows at the bottom: the screen scrolls down.</summary>
    public event Action? Grew;
    /// <summary>The screen scrolls to this row (a pin, a search hit).</summary>
    public event Action<string>? JumpRequested;
    /// <summary>The person sent something: the screen goes to it, wherever they were reading.</summary>
    public event Action? Sent;

    /// <summary>
    /// Opens a chat: its newest session, or <paramref name="sessionId"/> scrolled to <paramref name="messageId"/>
    /// (a search hit, a pin of another session).
    /// </summary>
    public void Open(long id, long? sessionId = null, long? messageId = null)
    {
        if (ChatId == id && timeline.Loaded && timeline.Latest && sessionId is null && messageId is null) return;
        Load(id, sessionId, messageId);
    }

    private void Load(long id, long? sessionId, long? messageId)
    {
        var same = ChatId == id;
        if (!same) Park();
        // Another chat's running message is not this one's (a wrong guess would cost a round trip).
        if (!same) turnEcho = null;
        var waiting = same ? timeline.PendingList : unsent.GetValueOrDefault(id)?.Pending;
        ChatId = id;
        // A send that is still in flight survives navigating around the same chat (the web keeps
        // its pending echoes the same way: they belong to the chat, not to the screen).
        timeline = new ChatTimeline(id, Busy: session.BusyChats.Contains(id), Pins: same ? timeline.PinList : null, Pending: waiting);
        timeline = WithOutbox(timeline);
        jumpTo = messageId;
        jumpPages = 0;
        olderAsked = 0;
        if (!same)
        {
            Unpark(id);
            pinIndex = 0;
        }
        Error = "";
        Info = "";
        OlderSession = false;
        SideSession = false;
        OlderRoom = false;
        StopTicker();
        ForgetText();
        Items.Clear();
        UpdateTitle();
        ShowQueue();
        session.Send(ClientFrames.ChatOpen(id, sessionId));
        Visible(true);
    }

    /// <summary>From an older session back to the newest one.</summary>
    [RelayCommand]
    public void BackToLatest()
    {
        if (ChatId != 0) Load(ChatId, null, null);
    }

    /// <summary>Leaves the chat (back to the list).</summary>
    public void Close()
    {
        Visible(false);
        Park();
        ChatId = 0;
        timeline = new ChatTimeline(0);
        StopTicker();
        ForgetText();
        Items.Clear();
        Pins = [];
        OlderSession = false;
        SideSession = false;
        OlderRoom = false;
        ShowQueue();
    }

    /// <summary>Puts what is being written aside under the open chat and empties the composer.</summary>
    private void Park()
    {
        if (ChatId != 0)
        {
            // A message still on its way (or refused: its bubble is the only copy of the words) stays with its chat.
            var pending = timeline.PendingList;
            if (Draft.Length > 0 || Staged.Count > 0 || Replying is not null || pending.Count > 0) unsent[ChatId] = new Unsent(Draft, Staged.ToList(), Replying, pending);
            else unsent.Remove(ChatId);
        }
        ClearComposer();
    }

    private void Unpark(long id)
    {
        if (!unsent.Remove(id, out var left)) return;
        Draft = left.Draft;
        Replying = left.Replying;
        foreach (var file in left.Staged) Staged.Add(file);
        OnPropertyChanged(nameof(CanSend));
    }

    private void ClearComposer()
    {
        Staged.Clear();
        Draft = "";
        Replying = null;
        OnPropertyChanged(nameof(CanSend));
    }

    /// <summary>Signed out: nothing written in that account stays, and an upload still on its way is dropped.</summary>
    public void ForgetUnsent()
    {
        signIn++;
        unsent.Clear();
        ClearComposer();
    }

    /// <summary>Where a file chosen right now belongs.</summary>
    public AttachTarget Target => new(ChatId, signIn);

    /// <summary>
    /// Whether the person looks at this chat: the core sends no notification for a chat someone is
    /// looking at, so a hidden window must say so (realtime.md 7.2).
    /// </summary>
    public void Visible(bool visible)
    {
        onScreen = visible;
        session.Send(ClientFrames.Presence(visible && ChatId != 0 ? ChatId : null, visible && ChatId != 0));
    }

    private void Reopen()
    {
        var sessionId = timeline.Session?.Id;
        var last = timeline.LastMessageId;
        // A card still waiting may have been decided meanwhile, which changes that older message: ask from just before it.
        if (timeline.MessageList.FirstOrDefault(message => message.Approval is { Status: "pending" }) is { } waiting) last = waiting.Id - 1;
        session.Send(session.CoreApi >= 1 && sessionId is not null && last is not null
            ? ClientFrames.ChatOpen(ChatId, sessionId, afterId: last)
            : ClientFrames.ChatOpen(ChatId));
        // Reloading is not looking: a window hidden in the tray stays "not looking" (or notifications stop).
        Visible(onScreen);
    }

    /// <summary>What follows the answer to a catch-up (<c>chat-open {afterId}</c>), realtime.md 7.3.</summary>
    private void CatchUp(ServerFrame.ChatHistory history, ChatTimeline before)
    {
        if (history.AfterId is null) return;
        // A new session began while away: show it, as opening the chat would.
        if (before.Latest && !timeline.Latest)
        {
            session.Send(ClientFrames.ChatOpen(ChatId));
            return;
        }
        // One page is not all of it: ask on from the newest message of this one.
        if (history.HasMore && history.Messages.Count > 0 && timeline.Session?.Id is { } shown)
        {
            session.Send(ClientFrames.ChatOpen(ChatId, shown, afterId: history.Messages.Max(message => message.Id)));
        }
    }

    private void UpdateTitle()
    {
        var chat = timeline.Chat ?? session.Chats.FirstOrDefault(item => item.Id == ChatId);
        Title = chat is null ? "" : session.ChatTitle(chat);
    }

    /// <summary>What the core says about a message sent from a chat that is not open now.</summary>
    private void SettleParked(ServerFrame frame)
    {
        var (clientId, failure) = frame switch
        {
            ServerFrame.ChatMessage echo => (echo.Message.ClientId, null),
            ServerFrame.Error error => (error.ClientId, error.Code is null ? error.Message : $"[{error.Code}] {error.Message}"),
            _ => ((string?)null, (string?)null),
        };
        if (clientId is null) return;
        foreach (var (id, left) in unsent.ToList())
        {
            if (!left.Pending.Any(sent => sent.ClientId == clientId)) continue;
            unsent[id] = left with
            {
                Pending = failure is null
                    ? left.Pending.Where(sent => sent.ClientId != clientId).ToList()
                    : left.Pending.Select(sent => sent.ClientId == clientId ? sent with { Failed = failure } : sent).ToList(),
            };
        }
    }

    private void OnFrame(ServerFrame frame)
    {
        SettleParked(frame);
        if (frame is ServerFrame.Error { RequestType: "rewind" }) again = null;
        // "Answer again" for a chat that is not on screen any more: the rewind happened, so the question goes out.
        if (frame is ServerFrame.Rewound away && again is { } waits && waits.ChatId == away.ChatId && away.ChatId != ChatId)
        {
            again = null;
            session.Send(ClientFrames.ChatSend(waits.ChatId, waits.Text, waits.Files.Select(file => file.Id).ToList(), NewClientId(), waits.ReplyTo));
        }
        if (ChatId == 0) return;
        KeepToolInput(frame);
        // Anything of the turn arriving again resets the silence watch (it counts only real quiet).
        if (frame is ServerFrame.ChatEvent or ServerFrame.ChatMessage or ServerFrame.ChatTurnMessages or ServerFrame.ChatHistory or ServerFrame.Busy)
        {
            quietSeconds = 0;
            hint.Quiet = "";
        }
        // A streamed token is not drawn on its own: every delta already queued is folded into one update.
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.TextDelta delta } streamed && timeline.Shows(streamed.ChatId, streamed.SessionId))
        {
            CollectStream(streamed.ChatId, streamed.SessionId, streamed.Agent, delta.Text, reasoning: false);
            return;
        }
        // Thinking is throttled exactly like text: one drawing per interval, never one per token.
        // An empty one is the "thinking began" signal: no words to fold, so it goes the plain way.
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.ReasoningDelta thought } thinking && thought.Text.Length > 0 && timeline.Shows(thinking.ChatId, thinking.SessionId))
        {
            CollectStream(thinking.ChatId, thinking.SessionId, thinking.Agent, thought.Text, reasoning: true);
            return;
        }
        // Anything that is not more words draws the words still waiting first, at once.
        DrawWaitingNow();
        var before = timeline;
        timeline = timeline.Reduce(frame, Clock());
        NoteToolCalls();
        // The answer ended (or another room came in): the next first words must not wait for this interval.
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.RunFinish } or ServerFrame.Busy { Done: true } or ServerFrame.ChatHistory) ReleaseHold();
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.RunFinish } ended && ended.ChatId == ChatId)
        {
            // A turn ended: a stop meant for it is done, and must not hit the next turn.
            // A run-start does neither (B1): the running turn's own run-start may only reach us after
            // the person typed an insert over it — counting it would retire a stop that is still due,
            // and clearing here would take the "stopping" line away while that turn still runs.
            turnSeq++;
            stopMeant = null;
            Stopping = false;
            stoppingChat = 0;
            turnEcho = null;
        }
        if (frame is ServerFrame.ChatMessage { Message.Role: "user" } echo && echo.ChatId == ChatId) turnEcho = echo.Message.ClientId;
        if (frame is ServerFrame.Busy { Done: true } settled && settled.ChatId == ChatId)
        {
            // The turn ended without a run-finish we counted (the finished bubble above says so):
            // count that ending too, so a stop armed for it cannot land on the next turn.
            if (before.Busy && before.Live is not { Finished: true }) turnSeq++;
            stopMeant = null;
            Stopping = false;
            stoppingChat = 0;
        }
        if (frame is ServerFrame.ChatHistory history && history.Chat.Id == ChatId)
        {
            jumpWaiting = false;
            if (history.BeforeId is null) AskContext();
            CatchUp(history, before);
        }
        // The finished answer is read aloud when the person chose so.
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.RunFinish { Reason: "stop" } finish } finished && finished.ChatId == ChatId && AutoSpeak && finish.Text.Length > 0)
        {
            SpeakRequested?.Invoke(Speech.Parse(finish.Text).Text, finish.Speech, finished.Agent);
        }
        if (frame is ServerFrame.Busy { Done: true } over && over.ChatId == ChatId) AskContext();
        switch (frame)
        {
            case ServerFrame.ChatChanged changed when changed.ChatId == ChatId && !timeline.Busy:
                Reopen();
                break;
            case ServerFrame.Busy { Done: true } done when done.ChatId == ChatId:
                // A core before api 1 has no chat-turn-messages: the stored answer comes with chat-open.
                if (session.CoreApi < 1) Reopen();
                if (before.Busy) Sound?.Invoke("done");
                break;
            case ServerFrame.QuestionResolved resolved:
                drafts.Forget(resolved.RequestId);
                break;
            case ServerFrame.Welcome:
                drafts.Reconnected();
                // The core may have been updated (or rolled back) while the socket was gone.
                coreCancels = null;
                // Its answer may have been lost with the old socket: the button must not wait for ever.
                SetFinishing(null);
                break;
            case ServerFrame.ChatEvent { Event: AgentEvent.Question } when timeline.QuestionList.Count > before.QuestionList.Count:
            case ServerFrame.ChatEvent { Event: AgentEvent.Permission } when timeline.PermissionList.Count > before.PermissionList.Count:
                Sound?.Invoke("permission");
                break;
            case ServerFrame.Chats or ServerFrame.Agents:
                UpdateTitle();
                break;
            case ServerFrame.Error error when error.RequestType is "chat-send" or "rewind" or "message-pin" or "message-react" or "session-finish" && error.ClientId is null:
                // The code says why (E-TIMEOUT, E-BUDGET…); the note in the chat log has it too.
                Error = error.Code is null ? error.Message : Failures.Said(error.Code, error.Message);
                if (error.RequestType == "session-finish") SetFinishing(null);
                break;
            case ServerFrame.Error { RequestType: "cancel-send" }:
                // A core from before WP2 does not know the frame: the local cancel already did its part,
                // and a stop of the running turn falls back to the old abort - only if that turn still runs.
                coreCancels = false;
                if (stopMeant is { } meant && ShouldAbort(meant.Turn, turnSeq, timeline.Busy))
                {
                    stopMeant = null;
                    session.Send(ClientFrames.Abort(ChatId), priority: true);
                    break;
                }
                stopMeant = null;
                Stopping = false;
                stoppingChat = 0;
                break;
            case ServerFrame.Rewound rewound when rewound.ChatId == ChatId:
                timeline = timeline.Without(rewindAsked);
                if (again is { } repeat && repeat.ChatId == ChatId)
                {
                    // Answer again: the same words go back out; what is in the box stays there.
                    again = null;
                    Deliver(repeat.Text, repeat.Files, repeat.ReplyTo, queued: false);
                }
                else
                {
                    // The message comes back into the composer to edit and send again (app.js 'rewound').
                    Draft = rewound.Text;
                    Replying = null;
                }
                Info = rewound.Restored.Count > 0 ? Loc.T("chat.put_back_file_s", ("n", rewound.Restored.Count), ("files", string.Join(", ", rewound.Restored))) : "";
                Error = rewound.Skipped.Count > 0 ? Loc.T("chat.some_files_could_not_be_put", ("files", string.Join(", ", rewound.Skipped))) : "";
                break;
        }
        if (!ReferenceEquals(before, timeline)) Render(before);
    }

    private static string Time(string iso) => DateTimeOffset.TryParse(iso, out var at) ? at.ToLocalTime().ToString("HH:mm") : "";

    // ---------- streaming: many deltas, at most one update per frame ----------

    /// <summary>Collects one streamed delta (text or thinking); the first of a run asks the UI thread to draw them all next turn.</summary>
    private void CollectStream(long chatId, long sessionId, string agent, string text, bool reasoning)
    {
        if (text.Length == 0) return;
        // Another room's words in the buffer would join this answer, and text and thinking must keep their
        // order: draw what waited first when either changes.
        if ((pendingText.Length > 0 || pendingReasoning.Length > 0) && (pendingChat != chatId || pendingSession != sessionId || pendingAgent != agent || pendingIsReasoning != reasoning)) DrawWaitingNow();
        pendingChat = chatId;
        pendingSession = sessionId;
        pendingAgent = agent;
        pendingIsReasoning = reasoning;
        (reasoning ? pendingReasoning : pendingText).Append(text);
        // The first words of an answer go out on the next turn; after a drawing, the rest waits for its interval.
        if (flushScheduled || holding) return;
        flushScheduled = true;
        session.Ui.PostNext(DrawWaiting);
    }

    /// <summary>The queued drawing: what waited, unless the last drawing's interval still runs (its timer draws it).</summary>
    private void DrawWaiting()
    {
        flushScheduled = false;
        if (holding || (pendingText.Length == 0 && pendingReasoning.Length == 0)) return;
        Draw();
    }

    /// <summary>Draws what waited at once, whatever the interval says: a non-text frame comes before it.</summary>
    private void DrawWaitingNow()
    {
        if (pendingText.Length == 0 && pendingReasoning.Length == 0) return;
        Draw();
    }

    /// <summary>Appends the waiting words (thinking first, then text: they never mix) to the open answer and draws it, once.</summary>
    private void Draw()
    {
        var reasoning = pendingReasoning.ToString();
        var text = pendingText.ToString();
        var chat = pendingChat;
        var room = pendingSession;
        var agent = pendingAgent;
        pendingReasoning.Clear();
        pendingText.Clear();
        // The screen moved on: what waited belongs to a room that is gone (its history has the words).
        if (chat != ChatId || !timeline.Shows(chat, room)) return;
        var before = timeline;
        var at = Clock();
        if (reasoning.Length > 0) timeline = timeline.AppendReasoning(chat, room, agent, reasoning, at);
        if (text.Length > 0) timeline = timeline.AppendText(chat, room, agent, text, at);
        NoteToolCalls();
        if (ReferenceEquals(before, timeline)) return;
        // The thinking line changes in place, with the same throttle as the words.
        UpdateHint();
        // Only the streaming bubble changed: the live row takes the words in place, the chat is not rebuilt.
        if (!(before.SameExceptLive(timeline) && ShowLiveInPlace())) Render(before);
        Hold();
    }

    /// <summary>No drawing for one interval: then what arrived meanwhile is drawn, as one update.</summary>
    private void Hold()
    {
        holding = true;
        var id = ++drawId;
        session.Ui.PostAfter(StreamEvery, () =>
        {
            if (id != drawId) return;
            holding = false;
            if (flushScheduled || (pendingText.Length == 0 && pendingReasoning.Length == 0)) return;
            flushScheduled = true;
            session.Ui.PostNext(DrawWaiting);
        });
    }

    /// <summary>Ends the interval now: the next words are drawn at once (an answer or a room ended).</summary>
    private void ReleaseHold()
    {
        drawId++;
        holding = false;
    }

    /// <summary>Text still waiting belongs to the room that was on screen; a switch drops it.</summary>
    private void ForgetText()
    {
        pendingText.Clear();
        pendingReasoning.Clear();
        pendingChat = 0;
        pendingSession = 0;
        pendingAgent = "";
        pendingIsReasoning = false;
        ReleaseHold();
    }

    // ---------- the seconds of a running answer: the thinking counter and the silence watch ----------

    /// <summary>Starts the one-second timer when a turn begins (once).</summary>
    private void StartTicker()
    {
        if (ticking) return;
        ticking = true;
        quietSeconds = 0;
        ScheduleTick();
    }

    private void ScheduleTick()
    {
        var id = ++tickId;
        session.Ui.PostAfter(TimeSpan.FromSeconds(1), () =>
        {
            if (id != tickId || !ticking) return;
            Tick();
            if (ticking) ScheduleTick();
        });
    }

    private void StopTicker()
    {
        if (!ticking) return;
        ticking = false;
        tickId++;
        quietSeconds = 0;
        hint.Quiet = "";
    }

    /// <summary>
    /// One second of a running turn: the thinking line counts on, and a chat that heard nothing at all
    /// for <see cref="QuietAfterSeconds"/> says so (a core that sends no thinking events is covered
    /// too, since this counts frames, not reasoning). Only text inside the live row changes.
    /// </summary>
    private void Tick()
    {
        if (!timeline.Busy)
        {
            StopTicker();
            return;
        }
        quietSeconds++;
        // A finished answer is not "stuck": the watch is for a turn that is still meant to say something.
        // Nor is one that waits for the person: the card on screen says so.
        var waiting = timeline.Live is not { Finished: true } && timeline.PermissionList.Count + timeline.QuestionList.Count == 0;
        hint.Quiet = !waiting || quietSeconds < QuietAfterSeconds ? ""
            : timeline.Live?.Thinking is { Running: true } ? Loc.T("chat.no_reply_yet")
            : Loc.T("chat.no_sound_for_seconds", ("seconds", quietSeconds));
        UpdateHint();
    }

    /// <summary>The thinking line mirrors the reply running now (it is drawn in place, never rebuilt).</summary>
    private void UpdateHint() => hint.Show(ThinkingPhase.Of(timeline, session.AgentName, Clock()), timeline.Live?.Thinking);

    /// <summary>The live rows on screen take the new words as they are; false when the list must be rebuilt instead.</summary>
    private bool ShowLiveInPlace()
    {
        var bubbles = timeline.EarlierList.Concat(timeline.Live is null ? [] : [timeline.Live]).ToList();
        var shown = Items.OfType<LiveItem>().ToList();
        if (bubbles.Count == 0 || shown.Count != bubbles.Count) return false;
        var parts = bubbles.Select((bubble, i) => LiveParts(bubble, timeline.Live is not null && i == bubbles.Count - 1)).ToList();
        for (var i = 0; i < bubbles.Count; i++)
        {
            if (shown[i].Key != $"live:{i}" || !shown[i].GrewOnly(parts[i], session.AgentName(bubbles[i].Agent), bubbles[i].Helper, bubbles[i].Finished)) return false;
        }
        for (var i = 0; i < bubbles.Count; i++) shown[i].ShowText(parts[i]);
        Grew?.Invoke();
        return true;
    }

    private FileItem File(AttachmentView file) =>
        new(file.Name, file.Mime, file.Kind, MimiApi.FilePath(file.Id), file.Caption.Length > 0 ? file.Caption : file.Text, file.DeletedAt is not null, file.Size);

    /// <summary>
    /// What the streaming bubble draws, in order: its thinking line (only on the answer running now),
    /// its words (the direction line taken out), tool rows, files and cards.
    /// </summary>
    private List<object> LiveParts(LiveBubble bubble, bool active)
    {
        var parts = new List<object>();
        // The thinking line leads the bubble and keeps its object for the whole answer, so the row is
        // never rebuilt just because its seconds changed.
        if (active) parts.Add(hint);
        parts.AddRange(bubble.Segments.Select(segment => segment switch
        {
            LiveSegment.Text text => (object)text.Shown,
            LiveSegment.Tool tool => new ToolRow(tool.Name, tool.Arg, tool.Risk, tool.Ok, tool.Output, tool.Id, toolInputs.GetValueOrDefault(tool.Id, "")),
            LiveSegment.File file => File(file.Attachment),
            LiveSegment.Card card => card.View,
            _ => "",
        }).Where(part => part is not string text || text.Length > 0));
        return parts;
    }

    private void Render(ChatTimeline before)
    {
        Busy = timeline.Busy;
        Transcribing = timeline.Transcribing;
        Viewing = timeline.Viewing;
        if (timeline.Busy) StartTicker();
        else StopTicker();
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(Status)); // the answering agent can change while Busy stays on
        OnPropertyChanged(nameof(HasStatus));
        HasMore = timeline.HasMore;
        OlderSession = timeline.Loaded && !timeline.Latest;
        SideSession = timeline.Loaded && timeline.ShowingSide;
        OlderRoom = timeline.Loaded && !timeline.Latest && !timeline.ShowingSide;
        CheckFinished();
        OnPropertyChanged(nameof(CanFinishSide));
        OnPropertyChanged(nameof(FinishSideLabel));
        if (!ReferenceEquals(timeline.PinList, before.PinList))
        {
            pinIndex = Math.Min(pinIndex, Math.Max(0, timeline.PinList.Count - 1));
            Pins = timeline.PinList;
        }
        if (timeline.Chat is not null && !ReferenceEquals(timeline.Chat, before.Chat)) UpdateTitle();
        if (!ReferenceEquals(timeline.Live, before.Live) || !ReferenceEquals(timeline.EarlierList, before.EarlierList)) liveVersion++;
        var rows = new List<ChatItem>();
        // A note ("stopped", an error) goes above the first thing the person said after it; the rest sit at the end.
        var placed = new bool[timeline.NoteList.Count];
        NoteItem NoteRow(int i) => new($"n:{i}", timeline.NoteList[i].Text, timeline.NoteList[i].Bad, timeline.NoteList[i].Detail);
        var room = Chat;
        var group = room?.Kind == "group";
        var regenerate = RegenerateTarget() is not null ? timeline.MessageList[^1].Id : 0;
        string? speaker = null; // the agent who spoke last since the person did
        DateOnly? lastDay = null;
        foreach (var message in timeline.MessageList)
        {
            var user = message.Role == "user";
            for (var i = 0; user && i < placed.Length; i++)
            {
                if (placed[i] || timeline.NoteList[i].After >= message.Id) continue;
                placed[i] = true;
                rows.Add(NoteRow(i));
            }
            var parsed = user ? new ParsedSpeech(message.Text, null) : Speech.Parse(message.Text);
            var failure = user ? null : Failures.Stored(message.Text);
            var item = new MessageItem(
                $"m:{message.Id}",
                message.Id,
                user,
                Who(message),
                failure ?? parsed.Text.Trim(),
                (message.Speech ?? parsed.Speech)?.Emotion,
                message.Files.Select(File).ToList(),
                string.Join(" · ", message.ToolList.Select(tool => tool.Summary.Length > 0 ? $"{tool.Name}: {tool.Summary}" : tool.Name)),
                Time(message.CreatedAt),
                message.Approval,
                message.ReplyTo is { } quote
                    ? $"{(quote.Role == "user" ? Loc.T("common.you") : session.AgentName(quote.Agent))}: {(quote.Text.Length > 0 ? MessageFormat.Preview(Speech.Parse(quote.Text).Text, 140) : Loc.T("chat.file"))}"
                    : null,
                message.ForwardedFrom is { } from ? $"↪ {Loc.T("chat.forwarded_from", ("who", from.From))}{(from.Chat.Length > 0 ? $" · {from.Chat}" : "")}" : null,
                message.ReactionList,
                message.Pinned,
                message.CardList,
                QuoteId: message.ReplyTo?.Id,
                CanRegenerate: message.Id == regenerate && !user,
                ToolRows: ToolRow.RowsOf(message.ToolList),
                Failed: failure is not null);
            // A message that draws nothing carries neither the day nor a face.
            if (CountsAsNewest(item))
            {
                if (DateTimeOffset.TryParse(message.CreatedAt, out var at) && DateOnly.FromDateTime(at.ToLocalTime().DateTime) is var day && day != lastDay)
                {
                    lastDay = day;
                    item = item with { Day = DayLabel(day, DateOnly.FromDateTime(DateTime.Now)) };
                }
                if (user) speaker = null;
                else
                {
                    var guest = group || (room?.AgentNames.Count > 0 && message.Agent != room.AgentNames[0]);
                    if (guest && message.Agent != speaker)
                    {
                        var agent = session.Agents.GetValueOrDefault(message.Agent);
                        item = item with
                        {
                            Face = agent?.Avatar is { } stamp ? MimiApi.AgentImagePath(agent.Name, "avatar", stamp, 256) : null,
                            FaceLetter = MessageFormat.Initial(session.AgentName(message.Agent)),
                            Answers = speaker is null ? null : Loc.T("chat.answers_who", ("who", session.AgentName(speaker))),
                        };
                    }
                    speaker = message.Agent;
                }
            }
            rows.Add(item);
        }
        PendingItem PendingRow(PendingMessage pending) =>
            new($"p:{pending.ClientId}", pending.Text, string.Join(", ", pending.AttachmentNames), PendingStatus(pending), pending.Failed is not null);
        // What waits behind the running answer is drawn after it, at the very end: above it, it pushed the
        // answer off the screen. (With only the two newest blocks shown, it stays above: the answer must show.)
        bool AfterAnswer(PendingMessage pending) => bubbleLevel == 2 && timeline.Busy && pending.Queued;
        foreach (var pending in timeline.RoomPending.Where(pending => !AfterAnswer(pending))) rows.Add(PendingRow(pending));
        var bubbles = timeline.EarlierList.Concat(timeline.Live is null ? [] : [timeline.Live]).ToList();
        // Only the answer running now carries the thinking line (a finished one keeps its words).
        UpdateHint();
        for (var i = 0; i < bubbles.Count; i++)
        {
            var bubble = bubbles[i];
            var active = timeline.Live is not null && i == bubbles.Count - 1;
            var parts = LiveParts(bubble, active);
            var key = $"live:{i}";
            var thinking = bubble.Thinking is { Running: true };
            // Only the words grew: the row stays the same object (its text changes in place), so the bubble is not built again.
            if (Items.FirstOrDefault(row => row.Key == key) is LiveItem shown && shown.GrewOnly(parts, session.AgentName(bubble.Agent), bubble.Helper, bubble.Finished))
            {
                shown.ShowText(parts);
                rows.Add(shown);
                continue;
            }
            rows.Add(new LiveItem(key, session.AgentName(bubble.Agent), parts, bubble.Helper, bubble.Finished, liveVersion, thinking));
        }
        for (var i = 0; i < placed.Length; i++)
        {
            if (!placed[i]) rows.Add(NoteRow(i));
        }
        foreach (var request in timeline.PermissionList)
        {
            rows.Add(new PermissionItem($"perm:{request.Id}", request, session.AgentName(request.Agent), PermissionItem.DetailOf(request)));
        }
        foreach (var request in timeline.QuestionList)
        {
            rows.Add(new QuestionItem($"ask:{request.Id}", drafts.For(request), session.AgentName(request.Agent)));
        }
        foreach (var task in timeline.TaskList) rows.Add(TaskRow(task));
        foreach (var pending in timeline.RoomPending.Where(AfterAnswer)) rows.Add(PendingRow(pending));
        if (!ReferenceEquals(timeline.Context, before.Context) || !ReferenceEquals(timeline.Session, before.Session) || !ReferenceEquals(timeline.SessionList, before.SessionList))
        {
            OnPropertyChanged(nameof(SessionLabel));
            OnPropertyChanged(nameof(ContextLabel));
            OnPropertyChanged(nameof(SessionChoices));
        }
        if (timeline.Context is { Detail: not null } told && !ReferenceEquals(told, before.Context))
        {
            detailed = told;
            OnPropertyChanged(nameof(ContextDetail));
        }
        // "แชตบนตัวละคร": 0 = only questions, 1 = really only the two newest message blocks
        // (the web filters the rows — never a crop of the list), 2 = everything.
        if (bubbleLevel < 2)
        {
            var cards = rows.Where(row => row is PermissionItem or QuestionItem).ToList();
            if (bubbleLevel == 0) rows = cards;
            else
            {
                // Only blocks with something to read count: an agent message that is just tool lines (or a streamed
                // answer with nothing but tool rows) draws nothing, and counting it left one lone bubble on screen.
                var messages = rows.Where(CountsAsNewest).ToList();
                rows = [.. cards, .. messages.Skip(Math.Max(0, messages.Count - 2))];
            }
        }
        Apply(rows);
        if (jumpTo is { } target && timeline.Loaded) Jump(target);
    }

    /// <summary>A row that is one of "the newest two message blocks": it has words, a file, a quote or an approval to show.</summary>
    internal static bool CountsAsNewest(ChatItem row) => row switch
    {
        MessageItem message => message.IsUser || message.HasText || message.HasFiles || message.HasCards || message.HasApproval || message.HasQuote || message.HasForwarded,
        PendingItem => true,
        LiveItem live => live.Thinking || live.Parts.Any(part => part is not ToolRow { IsChecklist: false }),
        _ => false,
    };

    internal static string DayLabel(DateOnly day, DateOnly today) =>
        day == today ? Loc.T("chat.day_today")
        : day == today.AddDays(-1) ? Loc.T("chat.day_yesterday")
        : day.Year == today.Year ? day.ToString("ddd d MMM", Loc.Culture)
        : day.ToString("d MMM yyyy", Loc.Culture);

    private string Who(ChatMessageView message) => message.Role == "user" ? Loc.T("common.you") : session.AgentName(message.Agent);

    /// <summary>The whole turn ended: the stored answer replaces the streaming one, and the pending row goes.</summary>
    private string PendingStatus(PendingMessage pending) =>
        PendingStatusOf(timeline.Busy, timeline.Transcribing, timeline.Viewing, pending.AttachmentKinds, pending.Failed, pending.Queued,
            retryNotes.GetValueOrDefault(pending.ClientId), ThinkingPhase.AgentOf(timeline) is { Length: > 0 } agent ? session.AgentName(agent) : "");

    /// <summary>How much of the chat shows over the character (the web's data-bubbles): 0 = only questions,
    /// 1 = the two newest message blocks, 2 = everything. The rows are really filtered, not cropped.</summary>
    private int bubbleLevel = 2;

    public int BubbleLevel
    {
        get => bubbleLevel;
        set
        {
            if (bubbleLevel == value) return;
            bubbleLevel = value;
            Render(timeline);
        }
    }

    /// <summary>The same rule without the timeline, so a test can hold it to every case.</summary>
    /// <param name="agent">The chat's agent as shown, never the app's name; empty when the chat does not say.</param>
    internal static string PendingStatusOf(bool busy, bool transcribing, bool viewing, IReadOnlyList<string>? kinds, string? failed, bool queued = false, string? retrying = null, string agent = "")
    {
        if (failed is not null) return failed;
        if (retrying is not null) return retrying;
        if (queued) return Loc.T("chat.queued_behind_the_current_reply");
        if (!busy) return Loc.T("chat.sending");
        var list = kinds ?? [];
        if (transcribing && list.Contains("audio")) return Loc.T("chat.transcribing");
        if (viewing && list.Contains("image")) return ThinkingPhase.Looking(agent);
        return Loc.T("common.replying");
    }

    private static readonly Dictionary<string, TextKey> TaskStatus = new()
    {
        ["queued"] = Loc.Key("chat.queued"),
        ["running"] = Loc.Key("chat.running"),
        ["awaiting_confirmation"] = Loc.Key("chat.waiting_for_approval"),
        ["paused"] = Loc.Key("chat.paused"),
        ["cancelled"] = Loc.Key("chat.cancelled"),
        ["completed"] = Loc.Key("chat.done"),
        ["failed"] = Loc.Key("chat.failed"),
        ["undone"] = Loc.Key("chat.rewound"),
    };

    private static string TaskStatusOf(string status) => TaskStatus.TryGetValue(status, out var key) ? Loc.T(key) : status;

    private static string Str(System.Text.Json.JsonElement json, string key) =>
        json.ValueKind == System.Text.Json.JsonValueKind.Object && json.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Num(System.Text.Json.JsonElement json, string key) =>
        json.ValueKind == System.Text.Json.JsonValueKind.Object && json.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number ? value.GetRawText() : "0";

    private static TaskItem TaskRow(TaskCard card)
    {
        var task = card.Task;
        var status = card.Status;
        var steps = task.TryGetProperty("steps", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array
            ? string.Join("\n", list.EnumerateArray().Select(step =>
            {
                var mark = Str(step, "status") switch { "done" => "✓", "running" => "…", "failed" => "✗", "skipped" => "–", "cancelled" => "■", _ => "○" };
                var detail = Str(step, "detail");
                return $"{mark} {Str(step, "title")}{(detail.Length > 0 ? $" — {detail}" : "")}";
            }))
            : "";
        var summary = new List<string>();
        if (task.TryGetProperty("plan", out var plan) && plan.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            summary.Add(Loc.T("chat.plan_file_s_in", ("n", Num(plan, "total")), ("folder", Str(plan, "folder")), ("policy", Str(plan, "policy"))));
        }
        if (task.TryGetProperty("receipt", out var receipt) && receipt.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            summary.Add(Loc.T("chat.result_moved_skipped_failed", ("summary", Str(receipt, "summary")), ("moved", Num(receipt, "moved")), ("skipped", Num(receipt, "skipped")), ("failed", Num(receipt, "failed"))));
        }
        if (task.TryGetProperty("undoReceipt", out var undone) && undone.ValueKind == System.Text.Json.JsonValueKind.Object) summary.Add($"{Loc.T("common.undo")}: {Str(undone, "summary")}");
        if (task.TryGetProperty("verification", out var check) && check.ValueKind == System.Text.Json.JsonValueKind.Object) summary.Add($"{Loc.T("chat.check")}: {Str(check, "summary")}");
        if (Str(task, "error") is { Length: > 0 } error) summary.Add($"{Loc.T("common.failed")}: {error}");
        var undoable = status == "completed" && receipt.ValueKind == System.Text.Json.JsonValueKind.Object && receipt.TryGetProperty("undoable", out var can) && can.ValueKind == System.Text.Json.JsonValueKind.True;
        return new TaskItem($"task:{card.Id}", card.Id, Str(task, "goal"), TaskStatusOf(status), steps, string.Join("\n", summary),
            CanPause: status is "running" or "queued", CanResume: status == "paused", CanCancel: status is "running" or "queued" or "paused" or "awaiting_confirmation", CanUndo: undoable);
    }

    /// <summary>pause / resume / cancel of a task card.</summary>
    public void TaskControl(string taskId, string action) =>
        session.Send(ClientFrames.Json("task-control", new System.Text.Json.Nodes.JsonObject { ["taskId"] = taskId, ["action"] = action }));

    /// <summary>Puts back the files a finished task moved, from its journal.</summary>
    public void TaskUndo(string taskId) => session.Send(ClientFrames.Json("task-undo", new System.Text.Json.Nodes.JsonObject { ["taskId"] = taskId }));

    // ---------- sessions (feature-inventory #14) ----------

    public string SessionLabel => timeline.Session is { } shown
        ? $"{(shown.Title.Length > 0 ? shown.Title : timeline.SessionList.FirstOrDefault(entry => entry.Id == shown.Id)?.Title is { Length: > 0 } listed ? listed : $"Session #{shown.Id}")}{(shown.Side ? $" ({Loc.T("chat.side_room")})" : timeline.Latest ? "" : $" ({Loc.T("chat.older")})")}"
        : "";

    /// <summary>"Context 23% · cache 80% · $0.012" for the header meter.</summary>
    public string ContextLabel => timeline.Context is { } context && context.WindowTokens > 0
        ? $"context {Math.Round(100.0 * context.UsedTokens / context.WindowTokens)}%{(context.CacheHitPct is { } cache ? $" · cache {Math.Round(cache)}%" : "")} · ${context.CostUsd:0.###}"
        : "";

    /// <summary>
    /// The chat's sessions for the session menu: (id, "title · date", current, pinned, chapter, archived, side).
    /// A side room stands indented right under its main room, wherever the list itself puts it.
    /// </summary>
    public IReadOnlyList<(long Id, string Label, bool Current, bool Pinned, bool Chapter, bool Archived, bool Side)> SessionChoices
    {
        get
        {
            var ordered = new List<SessionView>();
            foreach (var entry in timeline.SessionList)
            {
                // A side room follows its mother (and any side rooms of hers already placed), not its date.
                long? mother = entry.Side ? entry.ParentId : null;
                var at = mother is { } parent && parent != entry.Id ? ordered.FindIndex(placed => placed.Id == parent) : -1;
                if (at < 0) ordered.Add(entry);
                else
                {
                    var insert = at + 1;
                    while (insert < ordered.Count && ordered[insert].Side && ordered[insert].ParentId == mother) insert++;
                    ordered.Insert(insert, entry);
                }
            }
            return ordered.Select(entry => (
                entry.Id,
                $"{(entry.Side || entry.ParentId is { } parent && parent != entry.Id ? "  ↳ " : "")}{(entry.Title.Length > 0 ? entry.Title : $"Session #{entry.Id}")} · {ChatListViewModel.When(entry.LastMessageAt.Length > 0 ? entry.LastMessageAt : entry.CreatedAt, DateTimeOffset.Now)}{(entry.Unread ? $" · {Loc.T("chat.new")}" : "")}{(entry.Side ? $" · {Loc.T("chat.side_room")}" : "")}{(entry.Pinned ? " 📌" : "")}{(entry.IsChapter ? " 📖" : "")}{(entry.Archived ? $" · {Loc.T("chat.session_archive")}" : "")}",
                entry.Id == timeline.Session?.Id,
                entry.Pinned,
                entry.IsChapter,
                entry.Archived,
                entry.Side))
                .ToList();
        }
    }

    /// <summary>Starts a new session by hand; the next message goes there.</summary>
    [RelayCommand]
    public void NewSession()
    {
        if (ChatId == 0) return;
        if (!timeline.Latest) Load(ChatId, null, null);
        session.Send(ClientFrames.Json("session-new", new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId }));
    }

    public void OpenSession(long sessionId)
    {
        if (ChatId == 0) return;
        // The main room is opened without a sessionId (the core's current main); which room that is
        // comes from DefaultSessionId when the core sent one — SessionList[0] is only the fallback for
        // an older core, whose list is newest-first.
        var main = timeline.DefaultSessionId ?? (timeline.SessionList.Count > 0 ? timeline.SessionList[0].Id : null);
        if (main == sessionId) Load(ChatId, null, null);
        else Load(ChatId, sessionId, null);
    }

    /// <summary>Back to the chat's main room (from a side room or an older one).</summary>
    [RelayCommand]
    public void BackToMain()
    {
        if (ChatId != 0) Load(ChatId, null, null);
    }

    /// <summary>The core has side sessions: it sent <c>defaultSessionId</c> with a history or session list.</summary>
    public bool CoreSupportsSide => timeline.DefaultSessionId is not null;

    /// <summary>The side room being summarised now, and how often it was finished before; null = none.</summary>
    private (long SessionId, long Round)? finishing;

    /// <summary>The room on screen can be finished: not while its summary is being written.</summary>
    public bool CanFinishSide => finishing is not { } now || now.SessionId != timeline.Session?.Id;
    /// <summary>The words of the finish button: the summary takes a model call, so it says that it works.</summary>
    public string FinishSideLabel => Loc.T(CanFinishSide ? "chat.side_finish" : "chat.side_finishing");

    private void SetFinishing((long SessionId, long Round)? next)
    {
        finishing = next;
        OnPropertyChanged(nameof(CanFinishSide));
        OnPropertyChanged(nameof(FinishSideLabel));
    }

    /// <summary>The core counts a finish once the report is in the main room: then the button is free and says so.</summary>
    private void CheckFinished()
    {
        if (finishing is not { } now || timeline.SessionList.FirstOrDefault(room => room.Id == now.SessionId) is not { } room || room.FinishRound <= now.Round) return;
        SetFinishing(null);
        if (timeline.Session?.Id == room.Id) Info = Loc.T("chat.side_finished");
    }

    /// <summary>Finishes the side room on screen and reports back to the main room (the core answers with the report, or an error).</summary>
    [RelayCommand]
    public void FinishSide()
    {
        if (timeline.Session is not { Side: true } shown || !CanFinishSide) return;
        if (!CoreSupportsSide)
        {
            Error = Loc.T("chat.side_finish_needs_newer_core");
            return;
        }
        Error = "";
        Info = "";
        SetFinishing((shown.Id, timeline.SessionList.FirstOrDefault(room => room.Id == shown.Id)?.FinishRound ?? shown.FinishRound));
        session.Send(ClientFrames.SessionFinish(shown.Id));
    }

    /// <summary>
    /// The exact room a new message belongs to: the room on screen when it is not the main room and
    /// the core supports side sessions; otherwise null (the core's current main room, as before).
    /// </summary>
    internal long? SendTargetSessionId()
    {
        if (timeline.Session is not { } shown) return null;
        if (timeline.DefaultSessionId is not { } main) return null;
        return shown.Id == main ? null : shown.Id;
    }

    /// <summary>The session on screen, for the menu's pin/chapter/nest state.</summary>
    public SessionView? CurrentSession => timeline.Session;

    private void SessionUpdate(Action<JsonObject> fill)
    {
        if (ChatId == 0 || timeline.Session is null) return;
        var patch = new JsonObject { ["sessionId"] = timeline.Session.Id };
        fill(patch);
        session.Send(ClientFrames.JsonKeepingNulls("session-update", patch));
    }

    public void RenameSession(string title) => SessionUpdate(patch => patch["title"] = title);
    public void PinSession(bool on) => SessionUpdate(patch => patch["pinned"] = on);
    public void ChapterSession(bool on) => SessionUpdate(patch => patch["isChapter"] = on);
    public void ArchiveSession(bool on) => SessionUpdate(patch => patch["archived"] = on);
    public void MarkSessionUnread() => SessionUpdate(patch => patch["unread"] = true);
    public void NestSession(long? parentId) => SessionUpdate(patch => patch["parentId"] = parentId is { } id ? JsonValue.Create(id) : null);

    /// <summary>Copies the current session into a new one; with <paramref name="messageId"/> up to that message.</summary>
    public void ForkSession(long? messageId = null) => SessionUpdate(patch =>
    {
        patch["fork"] = true;
        if (messageId is { } id) patch["messageId"] = id;
    });

    private ServerFrame.SessionContext? detailed;
    private bool wantsDetail;

    /// <summary>What fills the shown session's context; null until asked for and answered.</summary>
    public System.Text.Json.JsonElement? ContextDetail =>
        detailed is { } frame && frame.ChatId == ChatId && (timeline.Session is null || frame.SessionId == timeline.Session.Id) ? frame.Detail : null;

    /// <summary>On while the context half of the chat settings is open: every context question then asks for the breakdown.</summary>
    public bool WantsContextDetail
    {
        get => wantsDetail;
        set
        {
            if (wantsDetail == value) return;
            wantsDetail = value;
            if (value) AskContext();
        }
    }

    private void AskContext()
    {
        if (ChatId == 0) return;
        var json = new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId };
        if (timeline.Session is { } shown) json["sessionId"] = shown.Id;
        if (wantsDetail) json["detail"] = true;
        session.Send(ClientFrames.Json("session-context", json));
    }

    // ---------- the chat itself: rename, members, delete, export ----------

    public ChatView? Chat => timeline.Chat ?? session.Chats.FirstOrDefault(item => item.Id == ChatId);

    /// <summary>Every agent, for the members of a group: (name, shown name).</summary>
    public IReadOnlyList<(string Name, string Shown)> AllAgents => session.Agents.Values.OrderBy(agent => agent.ShownName).Select(agent => (agent.Name, agent.ShownName)).ToList();

    /// <summary>In a group, the members to offer for the "@…" the caret is in (app.js renderMention); empty elsewhere.</summary>
    public IReadOnlyList<(string Name, string Shown)> MentionOptions(string text, int caret)
    {
        if (Chat is not { Kind: "group" } group || Mentions.At(text, caret) is not { } typing) return [];
        var members = group.AgentNames.Select(name => (name, session.Agents.TryGetValue(name, out var agent) ? agent.ShownName : name));
        return Mentions.Options(members, typing.Typed);
    }

    /// <summary>The tool calls seen in this chat's session since the app started (past turns are stored without them).</summary>
    public IReadOnlyList<ToolCallSeen> ToolCallsSeen => toolCalls.TryGetValue((ChatId, timeline.Session?.Id ?? 0), out var seen) ? seen.Values.ToList() : [];

    private readonly Dictionary<(long Chat, long Session), Dictionary<string, ToolCallSeen>> toolCalls = [];

    /// <summary>The whole input of the tool calls seen here, by call id: the timeline and the core's live view keep only a preview.</summary>
    private readonly Dictionary<string, string> toolInputs = [];
    private readonly Queue<string> toolInputOrder = [];

    /// <summary>Keeps a tool call's whole input for its row, forgetting the oldest past a hundred calls.</summary>
    private void KeepToolInput(ServerFrame frame)
    {
        if (frame is not ServerFrame.ChatEvent { Event: AgentEvent.ToolCall call } tool || call.Id.Length == 0) return;
        if (!timeline.Shows(tool.ChatId, tool.SessionId)) return;
        if (!toolInputs.ContainsKey(call.Id)) toolInputOrder.Enqueue(call.Id);
        toolInputs[call.Id] = call.Input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : call.Input.ToString();
        while (toolInputOrder.Count > 100) toolInputs.Remove(toolInputOrder.Dequeue());
    }

    private void NoteToolCalls()
    {
        foreach (var tool in timeline.Live?.Segments.OfType<LiveSegment.Tool>() ?? [])
        {
            var key = (ChatId, timeline.Session?.Id ?? 0);
            if (!toolCalls.TryGetValue(key, out var seen)) toolCalls[key] = seen = [];
            seen[tool.Id] = new ToolCallSeen(tool.Name, tool.Arg);
        }
    }

    /// <summary>สกิลของ agent ในแชตนี้ (ใช้แสดงคำใบ้ "/ชื่อสกิล" ใต้ช่องพิมพ์)</summary>
    public bool HasSkillCommands => ChatSkills().Count > 0;

    /// <summary>
    /// สกิลของ agent ที่เปิดแชตอยู่ เรียงตามที่ agent ระบุไว้ (app.js renderMention: เฉพาะสกิลที่
    /// core จะรันคำสั่งให้จริง) — คืนรายการว่างเมื่อ caret ไม่ได้อยู่ต้นข้อความหลัง "/"
    /// </summary>
    public IReadOnlyList<string> SlashOptions(string text, int caret)
    {
        if (Chat is null || Mentions.SlashTyping(text, caret) is not { } typed) return [];
        return Mentions.SlashOptions(ChatSkills(), typed);
    }

    public IReadOnlyList<string> ChatSkills()
    {
        var names = new List<string>();
        if (Chat is not { } chat) return names;
        foreach (var agentName in chat.AgentNames)
        {
            if (!session.Agents.TryGetValue(agentName, out var agent) || agent.Skills is not { } skills) continue;
            foreach (var skill in skills)
            {
                if (skill.Length > 0 && !names.Contains(skill)) names.Add(skill);
            }
        }
        return names;
    }

    public void UpdateChat(string? title, IReadOnlyList<string>? agents)
    {
        var json = new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId };
        if (title is not null) json["title"] = title;
        if (agents is not null) json["agents"] = new System.Text.Json.Nodes.JsonArray(agents.Select(agent => (System.Text.Json.Nodes.JsonNode?)agent).ToArray());
        session.Send(ClientFrames.Json("chat-update", json));
    }

    public void DeleteChat()
    {
        if (ChatId == 0) return;
        ClearComposer(); // nothing to keep for a chat that goes
        unsent.Remove(ChatId);
        if (ModelOverride.Length > 0) session.SetUi(ModelKey, null); // a later chat may get this number
        session.Send(ClientFrames.Json("chat-delete", new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId }));
    }

    // ---------- reading aloud (feature-inventory #20) ----------

    /// <summary>An answer to read aloud: (text, how it should sound, the agent that said it). The app's speaker does it.</summary>
    public event Action<string, SpeechStyle?, string>? SpeakRequested;

    /// <summary>Read every new answer aloud (the web's 🔊 auto, <c>mimi.autoSpeak</c> shared by the devices).</summary>
    public bool AutoSpeak
    {
        get => session.UiValue("mimi.autoSpeak") == "1";
        set
        {
            session.SetUi("mimi.autoSpeak", value ? "1" : null);
            OnPropertyChanged();
        }
    }

    public void Speak(long id)
    {
        if (Message(id) is { } message) SpeakRequested?.Invoke(TextOf(id), message.Speech ?? Speech.Parse(message.Text).Speech, message.Agent);
    }

    /// <summary>The line under the message box: what the keys do with the switch as it is.</summary>
    public string EnterHint => CtrlEnterQueues ? Loc.T("chat.enter_hint_queue") : Loc.T("chat.enter_hint_insert");

    // ---------- a model for this chat only ----------

    private string ModelKey => $"mimi.chat.{ChatId}.model";

    public bool CanPickModel => session.ChatModel && ChatId != 0;

    /// <summary>"provider/model" or a preset's name; "" = each agent's own model.</summary>
    public string ModelOverride => ChatId == 0 ? "" : session.UiValue(ModelKey) ?? "";

    public void PickModel(string reference)
    {
        if (ChatId == 0) return;
        session.SetUi(ModelKey, reference.Length > 0 ? reference : null);
        OnPropertyChanged(nameof(ModelOverride));
        AskContext(); // the context window follows the model
    }

    /// <summary>
    /// When off (the default, as in the Workspace and on the web), Enter queues behind a running answer and Ctrl+Enter
    /// interrupts it; when on, the other way round. Shared by the account (<c>mimi.ctrlEnterQueue</c>).
    /// </summary>
    public bool CtrlEnterQueues
    {
        get => SwapsKeys(session.UiValue("mimi.ctrlEnterQueue"));
        set
        {
            session.SetUi("mimi.ctrlEnterQueue", value ? "1" : "0");
            OnPropertyChanged();
        }
    }

    /// <summary>The stored value of <see cref="CtrlEnterQueues"/>; only somebody who chose it has "1".</summary>
    public static bool SwapsKeys(string? stored) => stored == "1";

    /// <summary>Scrolls to a message once it is on the page, loading older pages for it (up to <see cref="JumpPages"/>).</summary>
    private void Jump(long messageId)
    {
        if (timeline.MessageList.Any(message => message.Id == messageId))
        {
            jumpTo = null;
            JumpRequested?.Invoke($"m:{messageId}");
        }
        else if (jumpWaiting)
        {
            // the older page asked for is on its way
        }
        else if (timeline.HasMore && jumpPages < JumpPages)
        {
            jumpPages++;
            jumpWaiting = true;
            LoadOlder();
        }
        else
        {
            jumpTo = null;
        }
    }

    /// <summary>Puts the new rows in the list, touching only the rows that changed.</summary>
    private void Apply(List<ChatItem> rows)
    {
        var grew = rows.Count > Items.Count || (rows.Count > 0 && Items.Count > 0 && rows[^1].Key != Items[^1].Key);
        var keys = rows.Select(row => row.Key).ToHashSet();
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(Items[i].Key)) Items.RemoveAt(i);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < Items.Count && Items[i].Key == rows[i].Key)
            {
                if (!Items[i].Equals(rows[i])) Items[i] = rows[i];
                continue;
            }
            var found = -1;
            for (var j = i + 1; j < Items.Count; j++)
            {
                if (Items[j].Key == rows[i].Key)
                {
                    found = j;
                    break;
                }
            }
            if (found >= 0)
            {
                Items.Move(found, i);
                if (!Items[i].Equals(rows[i])) Items[i] = rows[i];
            }
            else
            {
                Items.Insert(i, rows[i]);
            }
        }
        while (Items.Count > rows.Count) Items.RemoveAt(Items.Count - 1);
        if (grew || timeline.Live is not null) Grew?.Invoke();
    }

    /// <summary>The send button: the same as Enter.</summary>
    [RelayCommand]
    public void Send() => Send(queued: !CtrlEnterQueues);

    /// <summary>
    /// ส่งข้อความ ระหว่าง AI กำลังตอบ: <paramref name="queued"/> เป็น false คือ "แทรก" — หยุดคำตอบที่กำลังมา
    /// แล้ว turn ของข้อความนี้เริ่มทันที, true คือ "เข้าคิว" — core ต่อคิวให้อยู่แล้ว รอคำตอบปัจจุบันจบก่อน
    /// </summary>
    public void Send(bool queued)
    {
        // The Windows text box parts its lines with a bare CR; everyone who reads a message expects LF.
        var text = Draft.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if ((text.Length == 0 && Staged.Count == 0) || ChatId == 0 || Uploading) return;
        var files = Staged.ToList();
        var replyTo = Replying?.Id;
        // Into the room on screen when the core can be told which room that is (a side room stays on
        // screen and the message goes there); on an older core a message typed in a non-main room
        // still goes to the newest session, which comes on screen first.
        var target = SendTargetSessionId();
        if (!timeline.Latest && target is null)
        {
            Load(ChatId, null, null);
        }
        Draft = "";
        Replying = null;
        Staged.Clear();
        OnPropertyChanged(nameof(CanSend));
        Deliver(text, files, replyTo, queued, target);
    }

    private string NewClientId() => $"w-{Environment.TickCount64:x}-{++sent}";

    private void Deliver(string text, IReadOnlyList<AttachmentView> files, long? replyTo, bool queued, long? sessionId = null)
    {
        var clientId = NewClientId();
        var before = timeline;
        var interrupt = !queued && timeline.Busy;
        timeline = timeline.AddPending(new PendingMessage(
            clientId,
            text,
            files.Select(file => file.Name).ToList(),
            null,
            files.Select(file => file.Kind).ToList(),
            DateTimeOffset.UtcNow.ToString("o"),
            queued && timeline.Busy,
            files,
            replyTo,
            sessionId));
        // แทรก: หยุดเฉพาะ turn ที่กำลังตอบตอนกด Enter — ถ้ารู้ clientId ของมัน ส่ง cancel-send ของตัวนั้นได้เลย
        // (core หยุดเฉพาะ turn นั้น ถ้าจบไปแล้วก็ไม่มีผล ลำดับเฟรมไม่สำคัญ) ไม่อย่างนั้นใช้ abort เดิม
        // "หลัง" ข้อความนี้ออกไปจริง และเฉพาะเมื่อ turn เดิมยังวิ่งอยู่ (ดู AbortTurn).
        // The abort fallback is registered BEFORE the send (B1): on the real app the dispatcher's
        // post runs inline on the UI thread, so the outbox's "sent" is delivered inside Send itself —
        // registering after it would miss that first chance and only a much later ack could stop the turn.
        // A core that knows send-first does both in one step: the message goes ahead of the queue and the
        // running turn it names is stopped after that, so no waiting message can start in between.
        var stops = interrupt && session.Api.ServerCaps?.Contains(ClientHello.SendFirst) == true ? RunningClientId() : null;
        if (stops is not null)
        {
            stopMeant = (turnSeq, stops);
            stopCarrier = clientId;
            stoppingChat = ChatId;
            Stopping = true;
        }
        var abortFallback = interrupt && stops is null && (coreCancels == false || RunningClientId() is null);
        if (abortFallback)
        {
            abortAfterSend[clientId] = turnSeq;
            // The person sees the stop at once, not when the slow link lets the message out.
            stoppingChat = ChatId;
            Stopping = true;
        }
        delivering = true;
        try
        {
            session.Send(ClientFrames.ChatSend(ChatId, text, files.Select(file => file.Id).ToList(), clientId, replyTo, sessionId: sessionId, first: interrupt, stops: stops));
        }
        finally
        {
            delivering = false;
        }
        if (interrupt && stops is null && !abortFallback && !StopRunningByClientId(turnSeq))
        {
            // Naming the running turn turned out impossible after all: fall back to the armed abort,
            // which the outbox's next word (a later "sent" while bytes arrive, or the ack) will fire.
            abortAfterSend[clientId] = turnSeq;
            stoppingChat = ChatId;
            Stopping = true;
        }
        else if (deferredAbort.Remove(clientId, out var armed))
        {
            // The "sent" arrived inline inside Send above; the chat-send frame is on its way now,
            // so the stop can go out right behind it, in this same call.
            AbortTurn(armed);
        }
        Sound?.Invoke("sent");
        Sent?.Invoke();
        Render(before);
    }

    // ---------- a send the core refused, or the link gave up on ----------

    /// <summary>
    /// Sends a refused or given-up message again. The outbox keeps the same <c>clientId</c> (the core
    /// dedups by it, so a message that did arrive is not stored twice); if the outbox forgot it, the
    /// same frame goes out under the same id.
    /// </summary>
    public void RetryPending(string clientId)
    {
        if (timeline.PendingList.FirstOrDefault(entry => entry.ClientId == clientId) is not { } failed) return;
        var before = timeline;
        timeline = timeline.ReplacePending(clientId, failed with { Failed = null });
        retryNotes.Remove(clientId);
        if (session.Socket.Outbox.Retry(clientId, DateTimeOffset.UtcNow))
        {
            session.Socket.Pump();
            Render(before);
        }
        else
        {
            // The same room as the first try (the outbox keeps the frame; this is only its fallback).
            session.Send(ClientFrames.ChatSend(ChatId, failed.Text, (failed.Files ?? []).Select(file => file.Id).ToList(), clientId, failed.ReplyTo, sessionId: failed.SessionId));
            Render(before);
        }
    }

    /// <summary>
    /// Takes a waiting message away (the cancel button, WP2b): the outbox stops sending it and its
    /// words and files go back to the box, so nothing is lost.
    /// </summary>
    public void DiscardPending(string clientId) => CancelPending(clientId);

    /// <summary>
    /// The cancel of one pending row (WP2b). A message still only on this machine is dropped with
    /// nothing sent at all; one that already left gets a <c>cancel-send</c> so the core stops exactly
    /// that message - not whatever turn the chat happens to run when the frame arrives. Either way
    /// the words, files and the reply come back to the box.
    /// </summary>
    public void CancelPending(string clientId)
    {
        if (timeline.PendingList.FirstOrDefault(entry => entry.ClientId == clientId) is not { } pending) return;
        // The core refused it (an error naming this clientId): nothing of it runs there, nothing to tell.
        var refused = session.Socket.Outbox.TryGet(clientId, out var entry) && entry.State == OutboxState.Failed && entry.Error is not null;
        var known = session.Socket.Outbox.Cancel(clientId, out var sent);
        // Not known any more means it was acked (or dropped): it may be queued or running on the
        // core, so the cancel still goes out. Only a frame that never left is purely local.
        var hadAbort = abortAfterSend.Remove(clientId);
        if (!refused && (!known || sent)) CancelSent(pending);
        // An insert taken back before it left: the turn it was typed over is not stopped after all.
        else if (hadAbort) NoStopLeft();
        else DropCarriedStop(clientId);
        TakeBackPending(clientId);
    }

    /// <summary>
    /// The message already left this machine: ask the core to drop or abort exactly it. The core's
    /// side of this is the <c>cancel-send</c> frame; a core that does not know it keeps the turn,
    /// which is why the local copy goes back to the box anyway.
    /// </summary>
    private void CancelSent(PendingMessage pending)
    {
        stoppingChat = ChatId;
        Stopping = true;
        session.Send(CancelFrames.CancelSend(ChatId, pending.ClientId), priority: true);
    }

    /// <summary>Removes the pending row and puts its words, files and the answered message back.</summary>
    private void TakeBackPending(string clientId)
    {
        if (timeline.PendingList.FirstOrDefault(entry => entry.ClientId == clientId) is not { } failed) return;
        retryNotes.Remove(clientId);
        abortAfterSend.Remove(clientId);
        deferredAbort.Remove(clientId);
        var before = timeline;
        timeline = timeline.ReplacePending(clientId, null);
        if (failed.Text.Length > 0) Draft = Draft.Trim().Length == 0 ? failed.Text : $"{Draft.TrimEnd()}\n{failed.Text}";
        takenBack = Draft;
        foreach (var file in failed.Files ?? [])
        {
            if (Staged.All(staged => staged.Id != file.Id)) Staged.Add(file);
        }
        if (failed.ReplyTo is { } answered && Replying is null) ReplyTo(answered);
        OnPropertyChanged(nameof(CanSend));
        Render(before);
    }

    /// <summary>The cancel of WP2b: the newest waiting message first (Esc), then the running answer.</summary>
    public void CancelLatestPending()
    {
        if (timeline.RoomPending.LastOrDefault() is { } last) CancelPending(last.ClientId);
    }

    /// <summary>
    /// Esc in the composer cancels / stops when the box is empty, or still holds exactly the words the
    /// last cancel put back (so Esc, Esc = take the message back, then stop the answer).
    /// </summary>
    public bool EscapeStops(string composerText) =>
        CanStop && (composerText.Trim().Length == 0 || (takenBack.Length > 0 && composerText.Replace("\r\n", "\n").Replace('\r', '\n') == takenBack.Replace("\r\n", "\n").Replace('\r', '\n')));

    /// <summary>Esc: the newest waiting message first, then the running answer (WP2b).</summary>
    public void Escape()
    {
        if (HasPending) CancelLatestPending();
        else Stop();
    }

    /// <summary>
    /// The client message the chat's running turn belongs to. The core's queue says it, but on a slow
    /// link that snapshot is parked behind the stream (peer-link), so the user message the turn stored
    /// (its echo comes right before the turn's events) stands in. A wrong one costs a round trip:
    /// <c>chat-cancelled unknown</c> falls back to <c>abort</c> for the same turn.
    /// </summary>
    private string? RunningClientId()
    {
        if (turnQueue.For(ChatId).FirstOrDefault(item => item.Status == "running") is { } running) return running.ClientId;
        // Never a "waiting" row: if that guess were wrong, cancel-send would drop a queued message.
        return timeline.Busy ? turnEcho : null;
    }

    /// <summary>
    /// The clientId of the user message the core stored since the last turn ended: the core sends it as
    /// the turn starts, so it is the running turn's own message (null before it arrives, or for a turn
    /// with no client message - then <c>abort</c> is used).
    /// </summary>
    private string? turnEcho;

    /// <summary>
    /// Stops the running turn by its own message (<c>cancel-send</c>, §9.8) so a stop that arrives late
    /// on a slow link cannot hit the next turn. False when that is not possible (the turn has no client
    /// message, or the core is from before WP2): the caller uses <c>abort</c>.
    /// </summary>
    private bool StopRunningByClientId(int intended)
    {
        if (coreCancels == false || RunningClientId() is not { } running) return false;
        stopMeant = (intended, running);
        stopCarrier = null;
        stoppingChat = ChatId;
        Stopping = true;
        session.Send(CancelFrames.CancelSend(ChatId, running), priority: true);
        return true;
    }

    // ---------- answer again ----------

    private sealed record Again(long ChatId, string Text, IReadOnlyList<AttachmentView> Files, long? ReplyTo);

    private Again? again;
    private long rewindAsked;

    /// <summary>The message whose answer is the newest thing in the chat, or null when there is nothing to redo.</summary>
    private ChatMessageView? RegenerateTarget()
    {
        if (timeline.ShowingSide || !timeline.Latest || timeline.Busy || timeline.PendingList.Count > 0 || timeline.Live is { Finished: false }) return null;
        if (timeline.MessageList.Count == 0 || timeline.MessageList[^1].Role == "user") return null;
        return timeline.MessageList.LastOrDefault(message => message.Role == "user");
    }

    /// <summary>
    /// Asks the newest question again: the conversation goes back to before it (files the agents changed are put
    /// back, as with a rewind — the caller says so first), then the same words and files are sent.
    /// </summary>
    public void Regenerate()
    {
        if (RegenerateTarget() is not { } question) return;
        if (RewindProblem(question.Id) is { } problem)
        {
            Error = problem;
            return;
        }
        again = new Again(ChatId, question.Text, question.Files.Where(file => file.DeletedAt is null).ToList(), question.ReplyTo?.Id);
        Error = "";
        rewindAsked = question.Id;
        session.Send(ClientFrames.Rewind(timeline.Session!.Id, question.Id));
    }

    [RelayCommand]
    public void Stop()
    {
        if (ChatId == 0) return;
        // Nothing running but a message waiting: the stop means "take that one back".
        if (!timeline.Busy && HasPending)
        {
            CancelLatestPending();
            return;
        }
        // The UI says it at once; run-finish reason "aborted" (or chat-cancelled) confirms later.
        if (StopRunningByClientId(turnSeq)) return;
        stoppingChat = ChatId;
        Stopping = true;
        session.Send(ClientFrames.Abort(ChatId), priority: true);
    }

    /// <summary>
    /// Stops the turn the person meant to interrupt: the one that was running when they pressed
    /// Enter. If it ended meanwhile (or the new message's turn already began) nothing is sent - a
    /// slow link must not make an old stop kill the message that just started.
    /// </summary>
    private void AbortTurn(int intended)
    {
        if (!ShouldAbort(intended, turnSeq, timeline.Busy))
        {
            NoStopLeft();
            return;
        }
        stoppingChat = ChatId;
        Stopping = true;
        session.Send(ClientFrames.Abort(ChatId), priority: true);
    }

    /// <summary>A stop shown for an insert that will not be sent after all: the line goes, unless another stop is on its way.</summary>
    private void NoStopLeft()
    {
        if (stopMeant is not null || abortAfterSend.Count > 0) return;
        Stopping = false;
        stoppingChat = 0;
    }

    /// <summary>The insert that carried the stop will not go out: the turn it named keeps going.</summary>
    private void DropCarriedStop(string clientId)
    {
        if (stopCarrier != clientId) return;
        stopCarrier = null;
        stopMeant = null;
        NoStopLeft();
    }

    /// <summary>The rule without the timeline, so a test can hold it: stop only the turn that was meant.</summary>
    internal static bool ShouldAbort(int intended, int current, bool busy) => busy && intended == current;

    private long olderAsked;

    /// <summary>The list reached its top: the page before is asked for, once.</summary>
    public void LoadOlderByScroll()
    {
        if (!HasMore || timeline.MessageList.Count == 0 || timeline.MessageList[0].Id == olderAsked) return;
        olderAsked = timeline.MessageList[0].Id;
        LoadOlder();
    }

    /// <summary>The original of a quoted message: scrolls there, loading older pages for it.</summary>
    public void GoToMessage(long id)
    {
        jumpTo = id;
        jumpPages = 0;
        jumpWaiting = false;
        Jump(id);
    }

    [RelayCommand]
    public void LoadOlder()
    {
        if (timeline.MessageList.Count == 0) return;
        session.Send(ClientFrames.ChatOpen(ChatId, timeline.Session?.Id, beforeId: timeline.MessageList[0].Id));
    }

    /// <summary>The answer to a permission card: scope once | task | session | always. It jumps the queue: the agent waits on it.</summary>
    public void Answer(string requestId, bool allow, string scope = "once") => session.Send(ClientFrames.PermissionResponse(requestId, allow, scope), priority: true);

    private readonly QuestionDrafts drafts = new();

    /// <summary>Sends the card's answers, or closes it without answering (<paramref name="answers"/> null).</summary>
    public void AnswerQuestion(string requestId, IReadOnlyList<QuestionAnswer>? answers) => session.Send(ClientFrames.QuestionResponse(requestId, answers));

    public void Approve(long approvalId, bool approved) => session.Send(ClientFrames.ApprovalDecide(approvalId, approved));

    // ---------- reply, forward, react, pin, rewind (feature-chat.js, app.js rewind) ----------

    private ChatMessageView? Message(long id) => timeline.MessageList.FirstOrDefault(message => message.Id == id);

    /// <summary>The text a message shows (without the agent's voice direction line), for copying.</summary>
    public string TextOf(long id) => Message(id) is { } message ? (message.Role == "user" ? message.Text : Speech.Parse(message.Text).Text).Trim() : "";

    public void ReplyTo(long id)
    {
        if (Message(id) is { } message) Replying = new ReplyTarget(id, Who(message), TextOf(id));
    }

    [RelayCommand]
    public void CancelReply() => Replying = null;

    /// <summary>Adds the emoji, or takes it back when the message has it already (the core toggles).</summary>
    public void React(long id, string emoji) => session.Send(ClientFrames.MessageReact(id, emoji));

    public void TogglePin(long id)
    {
        if (Message(id) is { } message) session.Send(ClientFrames.MessagePin(id, !message.Pinned));
    }

    public void Unpin(long id) => session.Send(ClientFrames.MessagePin(id, false));

    /// <summary>Sends a copy of the message (text and files) to another chat, marked as forwarded.</summary>
    public void Forward(long id, long toChat)
    {
        if (Message(id) is not { } message) return;
        var target = session.Chats.FirstOrDefault(chat => chat.Id == toChat);
        session.Send(ClientFrames.ChatSend(toChat, TextOf(id), message.Files.Select(file => file.Id).ToList(), null,
            forward: new ForwardedFrom(Who(message), Title)));
        Info = Loc.T("chat.forwarded_to", ("chat", target is null ? Loc.T("chat.that_chat") : session.ChatTitle(target)));
    }

    /// <summary>Why a message cannot be taken back now, or null when it can (the caller confirms first).</summary>
    public string? RewindProblem(long id)
    {
        if (Message(id) is not { Role: "user" }) return Loc.T("chat.only_your_own_messages_can_be");
        // Rewind (and answer again) is for the main room only — never a side room or an older one.
        if (timeline.ShowingSide || !timeline.Latest) return Loc.T("chat.rewinding_works_only_in_the_latest");
        if (Busy) return Loc.T("chat.wait_for_the_answer_to_finish");
        if (timeline.Session is null) return Loc.T("chat.the_chat_is_still_loading");
        return null;
    }

    /// <summary>
    /// Takes the conversation back to just before this message of the user: the core hides it and what came after,
    /// puts back files the agents changed, and the text returns to the composer (<c>rewound</c>).
    /// </summary>
    public void Rewind(long id)
    {
        if (RewindProblem(id) is { } problem)
        {
            Error = problem;
            return;
        }
        Error = "";
        again = null;
        rewindAsked = id;
        session.Send(ClientFrames.Rewind(timeline.Session!.Id, id));
    }

    /// <summary>The pin bar was clicked: go to the pin it shows, and show the next one.</summary>
    [RelayCommand]
    public void NextPin()
    {
        if (Pins.Count == 0) return;
        var pin = Pins[Math.Min(pinIndex, Pins.Count - 1)];
        pinIndex = (pinIndex + 1) % Pins.Count;
        OnPropertyChanged(nameof(PinLabel));
        OnPropertyChanged(nameof(PinText));
        GoTo(pin);
    }

    /// <summary>Scrolls to a pinned message, opening its session when it is another one.</summary>
    public void GoTo(PinView pin)
    {
        if (Message(pin.Id) is not null) JumpRequested?.Invoke($"m:{pin.Id}");
        else Open(ChatId, pin.SessionId, pin.Id);
    }

    /// <summary>
    /// Uploads a file to send with the next message (api-contract.md A.3, ≤ 25 MB), a picture with its caption.
    /// It waits in the chat it was chosen in (<paramref name="to"/>, taken before any wait; default: the open one),
    /// also when another chat is open by the time it is up. True when it is waiting in the chat on screen.
    /// </summary>
    public async Task<bool> Attach(Stream content, string name, string mime, string? caption = null, AttachTarget? to = null)
    {
        var target = to ?? Target;
        if (target.SignIn != signIn) return false;
        Error = "";
        uploads++;
        Uploading = true;
        try
        {
            var file = await session.Api.Upload(content, name, mime, string.IsNullOrWhiteSpace(caption) ? null : caption.Trim());
            if (target.SignIn != signIn) return false; // signed out while it went up
            if (target.ChatId == ChatId)
            {
                Staged.Add(file);
                return true;
            }
            var left = unsent.GetValueOrDefault(target.ChatId) ?? new Unsent("", [], null, []);
            unsent[target.ChatId] = left with { Staged = [.. left.Staged, file] };
            if (ChatId != 0) Info = Loc.T("chat.uploaded_it_waits_in_the_chat", ("name", name));
        }
        catch (Exception problem) when (problem is MimiHttpException or HttpRequestException or TaskCanceledException)
        {
            Error = Loc.T("chat.could_not_send", ("name", name), ("why", problem.Message));
        }
        finally
        {
            // One of several uploads ending must not let a message go while the others are still on their way.
            Uploading = --uploads > 0;
            OnPropertyChanged(nameof(CanSend));
        }
        return false;
    }

    [RelayCommand]
    public void Unstage(AttachmentView file)
    {
        Staged.Remove(file);
        OnPropertyChanged(nameof(CanSend));
    }
}
