using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>
/// The Code session open in the Workspace window: its <see cref="CodeTimeline"/>, and the requests that act on it
/// (open, send, stop, answer a permission question). One session is open at a time; frames of any other are ignored.
/// </summary>
public sealed class CodeChat
{
    private readonly MimiSession session;
    private readonly Func<string> newId;

    public CodeChat(MimiSession session, Func<string>? newId = null)
    {
        this.session = session;
        this.newId = newId ?? (() => Guid.NewGuid().ToString("N"));
        session.Frame += OnFrame;
        session.StateChanged += state =>
        {
            // A new connection missed whatever streamed meanwhile: ask for the log again (the core says if a turn is still running).
            if (state is SocketState.Online && Timeline is { } open)
            {
                session.Send(ClientFrames.CodeOpen(open.SessionId));
                AskSide(open.SessionId);
            }
        };
    }

    /// <summary>The open session, or null when none is.</summary>
    public CodeTimeline? Timeline { get; private set; }

    public long? OpenId => Timeline?.SessionId;

    public event Action? Changed;

    /// <summary>What waits for the open session's turn to end, oldest first.</summary>
    public IReadOnlyList<CodeQueuedView> Queue { get; private set; } = [];

    // ---------- what the dock's Plan and Activity tabs show for the open session ----------

    /// <summary>The plan files of the open session, newest first.</summary>
    public IReadOnlyList<CodePlanView> Plans { get; private set; } = [];

    /// <summary>Where the plan files are (on the core's computer).</summary>
    public string PlanFolder { get; private set; } = "";

    /// <summary>The plan on show and its text; null when the session has none.</summary>
    public string? PlanFile { get; private set; }

    public string PlanText { get; private set; } = "";

    /// <summary>The agent's tool calls in this session, newest first.</summary>
    public IReadOnlyList<CodeActivityView> Activity { get; private set; } = [];

    /// <summary>The questions, answers and mode changes of the session, newest first.</summary>
    public IReadOnlyList<CodeEventView> Events { get; private set; } = [];

    /// <summary>What this session's model calls have used (tokens, estimated cost).</summary>
    public CodeUsageView Usage { get; private set; } = new();

    /// <summary>The text the model was given, once it was asked for (<see cref="AskRawContext"/>).</summary>
    public RawContextView? RawContext { get; private set; }

    /// <summary>The core could not say (one older than this app does not know the question).</summary>
    public bool RawContextMissing { get; private set; }

    /// <summary>The agent saved a plan since the Plan tab was last looked at.</summary>
    public bool NewPlan { get; private set; }

    /// <summary>The commands the agent started in the background in this session's folder.</summary>
    public IReadOnlyList<CodeTaskView> Tasks { get; private set; } = [];

    /// <summary>The command whose output is shown (its pid) and that output.</summary>
    public long? TaskPid { get; private set; }

    public string TaskOutput { get; private set; } = "";

    /// <summary>How the next replies should be written (<see cref="ChatStyles"/>); sent with every message.</summary>
    public string Style { get; set; } = ChatStyles.Default;

    /// <summary>The MCP servers and skills switched off (<see cref="ExtensionChoice"/> keys); sent with every message.</summary>
    public IReadOnlyList<string> Off { get; set; } = [];

    public event Action? SideChanged;

    private bool plansKnown;
    private string readStamp = "";

    private void AskSide(long id)
    {
        session.Send(ClientFrames.CodePlans(id));
        session.Send(ClientFrames.CodeActivity(id));
        session.Send(ClientFrames.CodeTasks(id));
    }

    private void ResetSide()
    {
        Queue = [];
        Plans = [];
        PlanFolder = "";
        PlanFile = null;
        PlanText = "";
        Activity = [];
        Events = [];
        Usage = new CodeUsageView();
        RawContext = null;
        RawContextMissing = false;
        Tasks = [];
        TaskPid = null;
        TaskOutput = "";
        NewPlan = false;
        plansKnown = false;
        readStamp = "";
    }

    /// <summary>Shows one of the session's plans (its text is asked for).</summary>
    public void ReadPlan(string file)
    {
        if (Timeline is not { } open) return;
        PlanFile = file;
        PlanText = "";
        readStamp = Plans.FirstOrDefault(plan => plan.File == file)?.UpdatedAt ?? "";
        SideChanged?.Invoke();
        session.Send(ClientFrames.CodePlanRead(open.SessionId, file));
    }

    public void DeletePlan(string file)
    {
        if (Timeline is { } open) session.Send(ClientFrames.CodePlanDelete(open.SessionId, file));
    }

    /// <summary>The Plan tab was looked at.</summary>
    public void SeenPlan()
    {
        if (!NewPlan) return;
        NewPlan = false;
        SideChanged?.Invoke();
    }

    public void RefreshActivity()
    {
        if (Timeline is { } open) session.Send(ClientFrames.CodeActivity(open.SessionId));
    }

    /// <summary>Asks for the text the model was given; it can be long, so it only comes when somebody looks.</summary>
    public void AskRawContext()
    {
        if (Timeline is not { } open) return;
        RawContextMissing = false;
        session.Send(ClientFrames.CodeContext(open.SessionId));
    }

    public void RefreshTasks()
    {
        if (Timeline is not { } open) return;
        session.Send(ClientFrames.CodeTasks(open.SessionId));
        if (TaskPid is { } pid) session.Send(ClientFrames.CodeTaskOutput(open.SessionId, pid));
    }

    /// <summary>Shows the output of one background command (it is asked for).</summary>
    public void ReadTask(long pid)
    {
        if (Timeline is not { } open) return;
        TaskPid = pid;
        TaskOutput = "";
        SideChanged?.Invoke();
        session.Send(ClientFrames.CodeTaskOutput(open.SessionId, pid));
    }

    public void StopTask(long pid)
    {
        if (Timeline is { } open) session.Send(ClientFrames.CodeTaskStop(open.SessionId, pid));
    }

    /// <summary>Back from one command's output to the list.</summary>
    public void CloseTask()
    {
        if (TaskPid is null) return;
        TaskPid = null;
        TaskOutput = "";
        SideChanged?.Invoke();
    }

    private void OnSide(ServerFrame frame, long id)
    {
        switch (frame)
        {
            case ServerFrame.CodePlans plans when plans.Id == id:
            {
                var newest = plans.Plans.Count > 0 ? plans.Plans[0] : null;
                var before = Plans.Count > 0 ? Plans[0] : null;
                // A plan that was not there (or was replaced) since the list was first known is news.
                var isNew = plansKnown && newest is not null && (before is null || before.File != newest.File || before.UpdatedAt != newest.UpdatedAt);
                Plans = plans.Plans;
                PlanFolder = plans.Folder;
                plansKnown = true;
                if (isNew) NewPlan = true;
                var shown = PlanFile is null ? null : Plans.FirstOrDefault(plan => plan.File == PlanFile);
                if (shown is null)
                {
                    PlanFile = null;
                    PlanText = "";
                    if (newest is not null) ReadPlan(newest.File);
                }
                else if (isNew && newest is not null) ReadPlan(newest.File);
                else if (shown.UpdatedAt != readStamp) ReadPlan(shown.File);
                SideChanged?.Invoke();
                break;
            }
            case ServerFrame.CodePlan plan when plan.Id == id && plan.File == PlanFile:
                PlanText = plan.Markdown;
                SideChanged?.Invoke();
                break;
            case ServerFrame.CodeTasks tasks when tasks.Id == id:
                Tasks = tasks.Items;
                // A command that is gone from the list leaves its output behind.
                if (TaskPid is { } open && tasks.Items.All(task => task.Pid != open))
                {
                    TaskPid = null;
                    TaskOutput = "";
                }
                SideChanged?.Invoke();
                break;
            case ServerFrame.CodeTaskOutput output when output.Id == id && output.Pid == TaskPid:
                TaskOutput = output.Text;
                SideChanged?.Invoke();
                break;
            case ServerFrame.CodeTurnMessages turn when turn.Id == id:
                // A turn that just ended may have started (or stopped) a server.
                RefreshTasks();
                break;
            case ServerFrame.CodeContext context when context.Id == id:
                RawContext = context.Context;
                RawContextMissing = false;
                SideChanged?.Invoke();
                break;
            case ServerFrame.Error { RequestType: "code-context" }:
                RawContextMissing = RawContext is null;
                SideChanged?.Invoke();
                break;
            case ServerFrame.CodeActivity activity when activity.Id == id:
                Activity = activity.Items;
                Events = activity.Events;
                Usage = activity.Usage;
                SideChanged?.Invoke();
                break;
        }
    }

    /// <summary>Opens a session (it counts as read) and asks the core for its messages.</summary>
    public void Open(long id)
    {
        Timeline = new CodeTimeline(id);
        ResetSide();
        Changed?.Invoke();
        SideChanged?.Invoke();
        session.Send(ClientFrames.CodeOpen(id));
        AskSide(id);
    }

    public void Close()
    {
        if (Timeline is null) return;
        Timeline = null;
        ResetSide();
        Changed?.Invoke();
        SideChanged?.Invoke();
    }

    /// <summary>Asks for the page of messages before the oldest one on screen.</summary>
    public void LoadOlder()
    {
        if (Timeline is not { HasMore: true } open || open.MessageList.Count == 0) return;
        session.Send(ClientFrames.CodeOpen(open.SessionId, open.MessageList[0].Id));
    }

    /// <summary>
    /// Sends words to the open session; one that is still working puts them in its queue. False when nothing is open or
    /// the words are empty.
    /// </summary>
    public bool Send(string text)
    {
        text = text.Trim();
        if (Timeline is not { Gone: false } open || text.Length == 0) return false;
        var clientId = newId();
        // A message that will wait shows in the queue, not in the conversation.
        if (!open.Busy)
        {
            Timeline = open.AddPending(new PendingMessage(clientId, text, [], CreatedAt: DateTimeOffset.UtcNow.ToString("O")));
            Changed?.Invoke();
        }
        session.Send(ClientFrames.CodeSend(open.SessionId, text, clientId, Style, Off));
        return true;
    }

    /// <summary>
    /// Copies the open session and sends the words in the copy; the open one goes on untouched. The copy arrives as
    /// <see cref="CodeSessionBoard.Created"/>.
    /// </summary>
    public bool ForkSend(string text)
    {
        text = text.Trim();
        if (Timeline is not { Gone: false } open || text.Length == 0) return false;
        session.Send(ClientFrames.CodeSessionFork(open.SessionId, text, newId(), Style, Off));
        return true;
    }

    public void CancelQueued(long queueId)
    {
        if (Timeline is { } open) session.Send(ClientFrames.CodeQueueCancel(open.SessionId, queueId));
    }

    public void ResumeQueue()
    {
        if (Timeline is { } open) session.Send(ClientFrames.CodeQueueResume(open.SessionId));
    }

    public void Abort()
    {
        if (Timeline is { Busy: true } open) session.Send(ClientFrames.CodeAbort(open.SessionId));
    }

    /// <summary>Answers a permission question of the turn; the core then sends <c>permission-resolved</c>.</summary>
    public void Answer(string requestId, bool allow, string scope = "once") =>
        session.Send(ClientFrames.PermissionResponse(requestId, allow, scope));

    /// <summary>What has been chosen so far on each open question card.</summary>
    public QuestionDrafts Drafts { get; } = new();

    /// <summary>Sends a question card's answers, or closes it without answering (<paramref name="answers"/> null).</summary>
    public void AnswerQuestion(string requestId, IReadOnlyList<QuestionAnswer>? answers) =>
        session.Send(ClientFrames.QuestionResponse(requestId, answers));

    private void OnFrame(ServerFrame frame)
    {
        if (frame is ServerFrame.QuestionResolved over) Drafts.Forget(over.RequestId);
        if (frame is ServerFrame.Welcome) Drafts.Reconnected();
        if (Timeline is not { } open) return;
        OnSide(frame, open.SessionId);
        if (frame is ServerFrame.CodeQueue queue && queue.Id == open.SessionId)
        {
            Queue = queue.Items;
            // A message sent as the turn began waits after all: it leaves the conversation for the queue.
            var waiting = queue.Items.Select(item => item.ClientId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            Timeline = open with { Pending = open.PendingList.Where(sent => !waiting.Contains(sent.ClientId)).ToList() };
            Changed?.Invoke();
            return;
        }
        var next = open.Reduce(frame);
        if (ReferenceEquals(next, open) || next == open) return;
        Timeline = next;
        Changed?.Invoke();
    }
}
