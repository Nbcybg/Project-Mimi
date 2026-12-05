using System.Collections.ObjectModel;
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
    bool Pinned = false) : ChatItem(Key)
{
    public bool HasText => Text.Length > 0;
    public bool HasTools => Tools.Length > 0;
    public bool HasFiles => Files.Count > 0;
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
        && Pinned == other.Pinned && ReactionList.SequenceEqual(other.ReactionList);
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
    public override string ToString() => $"{Loc.T("common.you")}: {(Text.Length > 0 ? Text : Files)} — {Status}";
}

/// <summary>A tool row in a streaming answer: name, what it was given, and ✓ / ✗ when done.</summary>
public sealed record ToolRow(string Name, string Arg, string? Risk, bool? Ok, string Output)
{
    public string Mark => Ok switch { true => "✓", false => "✗", null => "…" };
}

public sealed record LiveItem(string Key, string Who, IReadOnlyList<object> Parts, string? Helper, bool Finished, int Version) : ChatItem(Key)
{
    public bool Thinking => Parts.Count == 0 && !Finished;
    public override string ToString() => $"{Who}: {(Thinking ? Loc.T("common.replying") : string.Join(" ", Parts.OfType<string>()))}";
}

public sealed record NoteItem(string Key, string Text, bool Bad) : ChatItem(Key)
{
    public override string ToString() => Text;
}

public sealed record PermissionItem(string Key, PermissionRequest Request, string Who, string DetailText) : ChatItem(Key)
{
    public bool CanGrant => !Request.NoGrant && !IsEmail;
    /// <summary>Sending mail is confirmed from the draft, not from the tool's summary line.</summary>
    public bool IsEmail => MailConfirmation.IsEmail(Request.Tool);
    public string Title => IsEmail ? Loc.T("chat.confirm_send_mail") : Request.Summary.Length > 0 ? Request.Summary : Loc.T("chat.wants_to_use", ("tool", Request.Tool));
    public string Detail => IsEmail ? $"{Loc.T("chat.mail_subject")}: {MailSubject}" : DetailText;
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

    private sealed record Unsent(string Draft, IReadOnlyList<AttachmentView> Staged, ReplyTarget? Replying, IReadOnlyList<PendingMessage> Pending);

    public ChatViewModel(MimiSession session)
    {
        this.session = session;
        session.Frame += OnFrame;
        session.Raw += OnQueueFrame;
        session.StateChanged += state =>
        {
            // Back online: catch up with what happened while the socket was gone (realtime.md 7.3).
            if (state is Net.SocketState.Online && ChatId != 0) Reopen();
            OnPropertyChanged(nameof(Online));
        };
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
        if (type != "queue") return;
        var dropped = turnQueue.Apply(json).Where(item => item.ChatId == ChatId && item.ClientId is not null).Select(item => item.ClientId!).ToHashSet();
        if (dropped.Count > 0)
        {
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
    // app.js (chat header): looking / transcribing first, then "<agent> กำลังตอบ…" while the answer is coming.
    public string Status
    {
        get
        {
            var looks = new List<string>();
            if (Viewing) looks.Add(Loc.T("chat.looking_at_the_pictures"));
            if (Transcribing) looks.Add(Loc.T("chat.transcribing"));
            if (looks.Count > 0) return string.Join(" · ", looks);
            if (!Busy) return "";
            if (timeline.HandoffTo is { } to)
            {
                return $"{session.AgentName(timeline.HandoffFrom ?? to)} {Loc.T("chat.is_handing_to")} {session.AgentName(to)}…";
            }
            if (timeline.SubAgent is { } sub && timeline.Live is { } main)
            {
                return $"{session.AgentName(main.Agent)} → {session.AgentName(sub)} {Loc.T("chat.is_working")}";
            }
            return timeline.Live is { Finished: false } live ? $"{session.AgentName(live.Agent)} {Loc.T("common.replying")}" : Loc.T("common.replying");
        }
    }
    public bool HasStatus => Status.Length > 0;
    public ChatTimeline Timeline => timeline;

    /// <summary>"sent", "done" or "permission": the app plays its chat sounds (media.md 6).</summary>
    public event Action<string>? Sound;
    /// <summary>New rows at the bottom: the screen scrolls down.</summary>
    public event Action? Grew;
    /// <summary>The screen scrolls to this row (a pin, a search hit).</summary>
    public event Action<string>? JumpRequested;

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
        var waiting = same ? timeline.PendingList : unsent.GetValueOrDefault(id)?.Pending;
        ChatId = id;
        // A send that is still in flight survives navigating around the same chat (the web keeps
        // its pending echoes the same way: they belong to the chat, not to the screen).
        timeline = new ChatTimeline(id, Busy: session.BusyChats.Contains(id), Pins: same ? timeline.PinList : null, Pending: waiting);
        jumpTo = messageId;
        jumpPages = 0;
        if (!same)
        {
            Unpark(id);
            pinIndex = 0;
        }
        Error = "";
        Info = "";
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
        Items.Clear();
        Pins = [];
        OlderSession = false;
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
        if (ChatId == 0) return;
        var before = timeline;
        timeline = timeline.Reduce(frame);
        if (frame is ServerFrame.ChatHistory history && history.Chat.Id == ChatId)
        {
            jumpWaiting = false;
            if (history.BeforeId is null) AskContext();
            CatchUp(history, before);
        }
        // The finished answer is read aloud when the person chose so.
        if (frame is ServerFrame.ChatEvent { Event: AgentEvent.RunFinish { Reason: "stop" } finish } finished && finished.ChatId == ChatId && AutoSpeak && finish.Text.Length > 0)
        {
            SpeakRequested?.Invoke(Speech.Parse(finish.Text).Text, finish.Speech);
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
            case ServerFrame.ChatEvent { Event: AgentEvent.Permission } when timeline.PermissionList.Count > before.PermissionList.Count:
                Sound?.Invoke("permission");
                break;
            case ServerFrame.Chats or ServerFrame.Agents:
                UpdateTitle();
                break;
            case ServerFrame.Error error when error.RequestType is "chat-send" or "rewind" or "message-pin" or "message-react" && error.ClientId is null:
                // The code says why (E-TIMEOUT, E-BUDGET…); the note in the chat log has it too.
                Error = error.Code is null ? error.Message : $"[{error.Code}] {error.Message}";
                break;
            case ServerFrame.Rewound rewound when rewound.ChatId == ChatId:
                // The message comes back into the composer to edit and send again (app.js 'rewound').
                Draft = rewound.Text;
                Replying = null;
                Info = rewound.Restored.Count > 0 ? Loc.T("chat.put_back_file_s", ("n", rewound.Restored.Count), ("files", string.Join(", ", rewound.Restored))) : "";
                Error = rewound.Skipped.Count > 0 ? Loc.T("chat.some_files_could_not_be_put", ("files", string.Join(", ", rewound.Skipped))) : "";
                break;
        }
        if (!ReferenceEquals(before, timeline)) Render(before);
    }

    private static string Time(string iso) => DateTimeOffset.TryParse(iso, out var at) ? at.ToLocalTime().ToString("HH:mm") : "";

    private FileItem File(AttachmentView file) =>
        new(file.Name, file.Mime, file.Kind, MimiApi.FilePath(file.Id), file.Caption.Length > 0 ? file.Caption : file.Text, file.DeletedAt is not null, file.Size);

    private void Render(ChatTimeline before)
    {
        Busy = timeline.Busy;
        Transcribing = timeline.Transcribing;
        Viewing = timeline.Viewing;
        OnPropertyChanged(nameof(Status)); // the answering agent can change while Busy stays on
        OnPropertyChanged(nameof(HasStatus));
        HasMore = timeline.HasMore;
        OlderSession = timeline.Loaded && !timeline.Latest;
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
        NoteItem NoteRow(int i) => new($"n:{i}", timeline.NoteList[i].Text, timeline.NoteList[i].Bad);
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
            rows.Add(new MessageItem(
                $"m:{message.Id}",
                message.Id,
                user,
                Who(message),
                parsed.Text.Trim(),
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
                message.Pinned));
        }
        foreach (var pending in timeline.PendingList)
        {
            rows.Add(new PendingItem($"p:{pending.ClientId}", pending.Text, string.Join(", ", pending.AttachmentNames), PendingStatus(pending), pending.Failed is not null));
        }
        var bubbles = timeline.EarlierList.Concat(timeline.Live is null ? [] : [timeline.Live]).ToList();
        for (var i = 0; i < bubbles.Count; i++)
        {
            var bubble = bubbles[i];
            var parts = bubble.Segments.Select(segment => segment switch
            {
                LiveSegment.Text text => (object)text.Shown,
                LiveSegment.Tool tool => new ToolRow(tool.Name, tool.Arg, tool.Risk, tool.Ok, tool.Output),
                LiveSegment.File file => File(file.Attachment),
                _ => "",
            }).Where(part => part is not string text || text.Length > 0).ToList();
            rows.Add(new LiveItem($"live:{i}", session.AgentName(bubble.Agent), parts, bubble.Helper, bubble.Finished, liveVersion));
        }
        for (var i = 0; i < placed.Length; i++)
        {
            if (!placed[i]) rows.Add(NoteRow(i));
        }
        foreach (var request in timeline.PermissionList)
        {
            rows.Add(new PermissionItem($"perm:{request.Id}", request, session.AgentName(request.Agent), $"{request.Tool} ({request.Risk}) {ChatTimeline.PreviewOf(request.Input)}"));
        }
        foreach (var task in timeline.TaskList) rows.Add(TaskRow(task));
        if (!ReferenceEquals(timeline.Context, before.Context) || !ReferenceEquals(timeline.Session, before.Session) || !ReferenceEquals(timeline.SessionList, before.SessionList))
        {
            OnPropertyChanged(nameof(SessionLabel));
            OnPropertyChanged(nameof(ContextLabel));
            OnPropertyChanged(nameof(SessionChoices));
        }
        // "แชตบนตัวละคร": 0 = only questions, 1 = really only the two newest message blocks
        // (the web filters the rows — never a crop of the list), 2 = everything.
        if (bubbleLevel < 2)
        {
            var cards = rows.Where(row => row is PermissionItem).ToList();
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
        MessageItem message => message.IsUser || message.HasText || message.HasFiles || message.HasApproval || message.HasQuote || message.HasForwarded,
        PendingItem => true,
        LiveItem live => live.Thinking || live.Parts.Any(part => part is not ToolRow),
        _ => false,
    };

    private string Who(ChatMessageView message) => message.Role == "user" ? Loc.T("common.you") : session.AgentName(message.Agent);

    /// <summary>The whole turn ended: the stored answer replaces the streaming one, and the pending row goes.</summary>
    private string PendingStatus(PendingMessage pending) =>
        PendingStatusOf(timeline.Busy, timeline.Transcribing, timeline.Viewing, pending.AttachmentKinds, pending.Failed, pending.Queued);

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
    internal static string PendingStatusOf(bool busy, bool transcribing, bool viewing, IReadOnlyList<string>? kinds, string? failed, bool queued = false)
    {
        if (failed is not null) return failed;
        if (queued) return Loc.T("chat.queued_behind_the_current_reply");
        if (!busy) return Loc.T("chat.sending");
        var list = kinds ?? [];
        if (transcribing && list.Contains("audio")) return Loc.T("chat.transcribing");
        if (viewing && list.Contains("image")) return Loc.T("chat.ai_is_looking_at_the_pictures");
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
        ? $"{(shown.Title.Length > 0 ? shown.Title : timeline.SessionList.FirstOrDefault(entry => entry.Id == shown.Id)?.Title is { Length: > 0 } listed ? listed : $"Session #{shown.Id}")}{(timeline.Latest ? "" : $" ({Loc.T("chat.older")})")}"
        : "";

    /// <summary>"Context 23% · cache 80% · $0.012" for the header meter.</summary>
    public string ContextLabel => timeline.Context is { } context && context.WindowTokens > 0
        ? $"context {Math.Round(100.0 * context.UsedTokens / context.WindowTokens)}%{(context.CacheHitPct is { } cache ? $" · cache {Math.Round(cache)}%" : "")} · ${context.CostUsd:0.###}"
        : "";

    /// <summary>The chat's sessions for the session menu: (id, "title · date").</summary>
    public IReadOnlyList<(long Id, string Label, bool Current, bool Pinned, bool Chapter, bool Archived)> SessionChoices => timeline.SessionList
        .Select(entry => (
            entry.Id,
            $"{(entry.ParentId is { } parent && parent != entry.Id ? "  ↳ " : "")}{(entry.Title.Length > 0 ? entry.Title : $"Session #{entry.Id}")} · {ChatListViewModel.When(entry.LastMessageAt.Length > 0 ? entry.LastMessageAt : entry.CreatedAt, DateTimeOffset.Now)}{(entry.Unread ? $" · {Loc.T("chat.new")}" : "")}{(entry.Pinned ? " 📌" : "")}{(entry.IsChapter ? " 📖" : "")}{(entry.Archived ? $" · {Loc.T("chat.session_archive")}" : "")}",
            entry.Id == timeline.Session?.Id,
            entry.Pinned,
            entry.IsChapter,
            entry.Archived))
        .ToList();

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
        if (timeline.SessionList.Count > 0 && timeline.SessionList[0].Id == sessionId) Load(ChatId, null, null);
        else Load(ChatId, sessionId, null);
    }

    /// <summary>The session on screen, for the menu's pin/chapter/nest state.</summary>
    public SessionView? CurrentSession => timeline.Session;

    private void SessionUpdate(Action<JsonObject> fill)
    {
        if (ChatId == 0 || timeline.Session is null) return;
        var patch = new JsonObject { ["sessionId"] = timeline.Session.Id };
        fill(patch);
        session.Send(ClientFrames.Json("session-update", patch));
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

    private void AskContext()
    {
        if (ChatId == 0) return;
        var json = new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId };
        if (timeline.Session is { } shown) json["sessionId"] = shown.Id;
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

    private List<string> ChatSkills()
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
        session.Send(ClientFrames.Json("chat-delete", new System.Text.Json.Nodes.JsonObject { ["chatId"] = ChatId }));
    }

    // ---------- reading aloud (feature-inventory #20) ----------

    /// <summary>An answer to read aloud: (text, how it should sound). The app's speaker does it.</summary>
    public event Action<string, SpeechStyle?>? SpeakRequested;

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
        if (Message(id) is { } message) SpeakRequested?.Invoke(TextOf(id), message.Speech ?? Speech.Parse(message.Text).Speech);
    }

    /// <summary>
    /// When on (the default), Ctrl+Enter queues a message behind the current answer; when off, Enter queues
    /// and Ctrl+Enter is just a new line. Shared by the account (<c>mimi.ctrlEnterQueue</c>).
    /// </summary>
    public bool CtrlEnterQueues
    {
        get => session.UiValue("mimi.ctrlEnterQueue") != "0";
        set
        {
            session.SetUi("mimi.ctrlEnterQueue", value ? "1" : "0");
            OnPropertyChanged();
        }
    }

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

    [RelayCommand]
    public void Send() => Send(queued: false);

    /// <summary>
    /// ส่งข้อความ ระหว่าง AI กำลังตอบ: <paramref name="queued"/> เป็น false คือ "แทรก" — หยุดคำตอบที่กำลังมา
    /// แล้ว turn ของข้อความนี้เริ่มทันที, true คือ "เข้าคิว" — core ต่อคิวให้อยู่แล้ว รอคำตอบปัจจุบันจบก่อน
    /// </summary>
    public void Send(bool queued)
    {
        var text = Draft.Trim();
        if ((text.Length == 0 && Staged.Count == 0) || ChatId == 0 || Uploading) return;
        var clientId = $"w-{Environment.TickCount64:x}-{++sent}";
        var files = Staged.ToList();
        if (!timeline.Latest)
        {
            // The message goes into the newest session: show that one, then send.
            Load(ChatId, null, null);
        }
        var before = timeline;
        var interrupt = !queued && timeline.Busy;
        timeline = timeline.AddPending(new PendingMessage(
            clientId,
            text,
            files.Select(file => file.Name).ToList(),
            null,
            files.Select(file => file.Kind).ToList(),
            DateTimeOffset.UtcNow.ToString("o"),
            queued && timeline.Busy));
        session.Send(ClientFrames.ChatSend(ChatId, text, files.Select(file => file.Id).ToList(), clientId, Replying?.Id));
        // แทรก: ข้อความเข้าคิวฝั่ง core ไปแล้ว คำสั่งหยุดจะปิด turn ปัจจุบัน แล้วคิวเริ่ม turn ของเราทันที
        if (interrupt) Stop();
        Draft = "";
        Replying = null;
        Staged.Clear();
        OnPropertyChanged(nameof(CanSend));
        Sound?.Invoke("sent");
        Render(before);
    }

    [RelayCommand]
    public void Stop()
    {
        if (ChatId != 0) session.Send(ClientFrames.Abort(ChatId));
    }

    [RelayCommand]
    public void LoadOlder()
    {
        if (timeline.MessageList.Count == 0) return;
        session.Send(ClientFrames.ChatOpen(ChatId, timeline.Session?.Id, beforeId: timeline.MessageList[0].Id));
    }

    /// <summary>The answer to a permission card: scope once | task | session | always.</summary>
    public void Answer(string requestId, bool allow, string scope = "once") => session.Send(ClientFrames.PermissionResponse(requestId, allow, scope));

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
        if (!timeline.Latest) return Loc.T("chat.rewinding_works_only_in_the_latest");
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
