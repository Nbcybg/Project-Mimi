namespace Mimi.Core.Chat;

/// <summary>Which part of a reply the thinking line shows.</summary>
public enum ThinkingStage
{
    /// <summary>Nothing to say: the line is hidden.</summary>
    None,
    /// <summary>The message is on its way and no answer began yet.</summary>
    Sending,
    /// <summary>The model is looking at the pictures that were sent.</summary>
    Looking,
    /// <summary>The model is turning a voice message into text.</summary>
    Transcribing,
    /// <summary>The model is writing a tool call's arguments.</summary>
    Tool,
    /// <summary>The model is thinking, or the answer has not begun yet.</summary>
    Thinking,
    /// <summary>The thinking stretch is over: the line is the thought's summary.</summary>
    Done,
}

/// <summary>
/// The thinking line of a reply at one moment, from the chat's real state (never a timer): its words,
/// whether something is still in progress (the spinner turns, the label shimmers), the agent it speaks
/// of, and how many tool steps ran.
/// </summary>
/// <param name="Agent">The agent of this chat, as its shown name; empty when the chat does not say which.</param>
/// <param name="Steps">The tool calls of the answer so far.</param>
public sealed record ThinkingPhase(ThinkingStage Stage, string Text, bool Waiting, string Agent = "", int Steps = 0)
{
    /// <summary>Nothing to show.</summary>
    public static readonly ThinkingPhase None = new(ThinkingStage.None, "", false);

    public bool IsNone => Stage == ThinkingStage.None;
    public bool Done => Stage == ThinkingStage.Done;

    /// <summary>
    /// The agent of this chat, never the app's name: the one answering now, else the chat's only agent,
    /// else the agent that answered last in it, else empty (a group chat before anyone answered — the
    /// words then name nobody rather than guess).
    /// </summary>
    public static string AgentOf(ChatTimeline timeline) =>
        timeline.Live?.Agent is { Length: > 0 } live ? live
        : timeline.Chat?.AgentNames is { Count: 1 } only ? only[0]
        : timeline.MessageList.LastOrDefault(message => message.Role != "user" && message.Agent.Length > 0)?.Agent ?? "";

    /// <summary>
    /// The phase as <paramref name="timeline"/> is at <paramref name="at"/>. Pure: the same state and
    /// clock always give the same words, and the seconds come from when thinking really began.
    /// </summary>
    /// <param name="shownName">How an agent's name is shown (session.AgentName).</param>
    public static ThinkingPhase Of(ChatTimeline timeline, Func<string, string> shownName, DateTimeOffset at)
    {
        var live = timeline.Live;
        var id = AgentOf(timeline);
        var agent = id.Length > 0 ? shownName(id) : "";
        var steps = live?.Segments.OfType<LiveSegment.Tool>().Count() ?? 0;
        if (timeline.Viewing) return new(ThinkingStage.Looking, Looking(agent), true, agent, steps);
        if (timeline.Transcribing) return new(ThinkingStage.Transcribing, Loc.T("chat.transcribing"), true, agent, steps);
        // A card waits for the person: the one thing to say, whatever the model was doing before it asked.
        if (timeline.PermissionList.Count + timeline.QuestionList.Count > 0) return new(ThinkingStage.Tool, Loc.T("chat.waiting_for_you"), true, agent, steps);
        if (live?.WritingTool is { Length: > 0 } writing)
        {
            var text = writing switch
            {
                "web_search" => Loc.T("chat.searching_the_web"),
                "web_fetch" => Loc.T("chat.reading_a_web_page"),
                _ => Loc.T("chat.preparing_tool", ("tool", writing)),
            };
            return new(ThinkingStage.Tool, text, true, agent, steps);
        }
        if (live?.Thinking is { Running: true } running)
        {
            return new(ThinkingStage.Thinking, Thinking(agent, Seconds(running.Elapsed(at))), true, agent, steps);
        }
        if (live?.Thinking is { } ended) return new(ThinkingStage.Done, Thought(ended.Elapsed(at), steps), false, agent, steps);
        // A quick answer with tools still took steps worth one line.
        if (live is { Finished: true }) return steps > 0 ? new(ThinkingStage.Done, Thought(TimeSpan.Zero, steps), false, agent, steps) : None with { Agent = agent };
        // The answer began but no word came yet (a slow model, a slow network): still waiting, no seconds
        // to count since the model has not said it is thinking.
        if (live is not null && !live.Segments.Any(segment => segment is LiveSegment.Text { Raw.Length: > 0 }))
        {
            return new(ThinkingStage.Thinking, Thinking(agent, null), true, agent, steps);
        }
        if (live is null && timeline.Busy) return new(ThinkingStage.Thinking, Thinking(agent, null), true, agent, steps);
        // Not over an answer whose words are coming in: the message waits in the queue and says so itself.
        if (live is null && timeline.RoomPending.Count > 0) return new(ThinkingStage.Sending, Loc.T("chat.sending"), true, agent, steps);
        return None with { Agent = agent };
    }

    /// <summary>"Eva is looking at the pictures…", or with no agent known "AI is looking at the pictures…".</summary>
    public static string Looking(string agent) =>
        agent.Length > 0 ? Loc.T("chat.agent_looking_at_the_pictures", ("agent", agent)) : Loc.T("chat.ai_is_looking_at_the_pictures");

    /// <summary>"Eva is thinking… 12 s"; without seconds while the model has not begun; without a name when none is known.</summary>
    private static string Thinking(string agent, int? seconds) => (agent.Length > 0, seconds) switch
    {
        (true, { } s) => Loc.T("chat.agent_thinking_seconds", ("agent", agent), ("seconds", s)),
        (true, null) => Loc.T("chat.agent_thinking", ("agent", agent)),
        (false, { } s) => Loc.T("chat.thinking_seconds", ("seconds", s)),
        (false, null) => Loc.T("chat.thinking"),
    };

    /// <summary>Whole seconds, never negative (a clock that went back says 0).</summary>
    private static int Seconds(TimeSpan elapsed) => Math.Max(0, (int)elapsed.TotalSeconds);

    /// <summary>"Thought for N s", and how many steps when tools ran.</summary>
    private static string Thought(TimeSpan elapsed, int steps) =>
        Loc.T("chat.thought_for_seconds", ("seconds", Seconds(elapsed)))
        + (steps > 0 ? Loc.T("chat.thought_steps", ("steps", steps)) : "");
}
