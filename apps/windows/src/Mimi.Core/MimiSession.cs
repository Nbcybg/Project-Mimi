using Mimi.Core.Chat;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core;

/// <summary>Runs work on the UI thread (WinUI's DispatcherQueue in the app, inline in tests).</summary>
public interface IUiDispatcher
{
    void Post(Action action);

    /// <summary>
    /// Runs the action on a later turn of the UI thread, never inline: streaming folds every frame already
    /// queued into one update instead of drawing each token. A dispatcher with no queue runs it at once.
    /// </summary>
    void PostNext(Action action);

    /// <summary>
    /// Runs the action on the UI thread after at least <paramref name="delay"/>: streaming draws at most one
    /// update per interval, and the first words are not delayed. A dispatcher without a clock runs it at once.
    /// </summary>
    void PostAfter(TimeSpan delay, Action action);
}

public sealed class InlineDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
    public void PostNext(Action action) => action();
    public void PostAfter(TimeSpan delay, Action action) => action();
}

/// <summary>
/// One signed-in connection to a core or gateway: the HTTP client, the socket, and what every screen
/// shares (agents, chats, who is busy). Frames arrive on the UI thread through <see cref="Frame"/>.
/// </summary>
public sealed class MimiSession : IDisposable
{
    private readonly IUiDispatcher ui;
    private string? server;
    private string? token;

    public MimiSession(HttpClient http, IUiDispatcher ui, string appVersion, Func<IWebSocketConnection>? connect = null, TimeSpan? pingEvery = null)
    {
        this.ui = ui;
        AppVersion = appVersion;
        Api = new MimiApi(http, () => server, () => token);
        Socket = new MimiSocket(connect ?? (() => new ClientWebSocketConnection()), () => (server, token), appVersion, pingEvery);
        Socket.Frame += frame => ui.Post(() => OnFrame(frame));
        Socket.Raw += (type, json) => ui.Post(() => OnRaw(type, json));
        Socket.StateChanged += next => ui.Post(() => OnState(next));
        Socket.Outbox.Changed += entry => ui.Post(() => OutboxChanged?.Invoke(entry));
    }

    /// <summary>The UI thread work is posted to (a test gives it a queue it pumps).</summary>
    public IUiDispatcher Ui => ui;

    /// <summary>A queued send changed (retrying, failed, confirmed), on the UI thread (WP3).</summary>
    public event Action<Net.OutboxEntry>? OutboxChanged;

    /// <summary>The sends still waiting for the core (WP3).</summary>
    public Net.Outbox Outbox => Socket.Outbox;

    /// <summary>The measured link is far below a normal network (the slow-network plan).</summary>
    public bool SlowLink => Socket.SlowLink;

    /// <summary>Bytes a second from the core as last measured (0 = unknown).</summary>
    public double BytesPerSecond => Socket.BytesPerSecond;

    /// <summary>Every frame but pongs and chat events as JSON (type, frame), on the UI thread: the management screens.</summary>
    public event Action<string, System.Text.Json.JsonElement>? Raw;

    /// <summary>The shared screen settings changed (a welcome or a `ui` frame), on the UI thread — screens repaint from them.</summary>
    public event Action? UiChanged;

    private readonly List<(Func<string, System.Text.Json.JsonElement, bool> Match, TaskCompletionSource<System.Text.Json.JsonElement> Done)> asks = [];

    private readonly Dictionary<string, string> shared = [];

    /// <summary>A screen setting shared by the user's devices (welcome.ui, `ui` frames), or null.</summary>
    public string? UiValue(string key) => shared.TryGetValue(key, out var value) ? value : null;

    /// <summary>Every shared screen setting as last heard (node presets are read from these).</summary>
    public IReadOnlyDictionary<string, string> UiValues => shared;

    /// <summary>Changes a shared screen setting (null removes it); the other devices hear of it.</summary>
    public void SetUi(string key, string? value)
    {
        if (value is null) shared.Remove(key);
        else shared[key] = value;
        Send(ClientFrames.Json("ui-set", new System.Text.Json.Nodes.JsonObject { ["values"] = new System.Text.Json.Nodes.JsonObject { [key] = value } }));
    }

    private void OnRaw(string type, System.Text.Json.JsonElement json)
    {
        var uiChanged = false;
        if (type == "welcome")
        {
            // What this core does for this connection (realtime.md §9.1); none listed = a core before API 3.
            var caps = new HashSet<string>(StringComparer.Ordinal);
            if (json.TryGetProperty("caps", out var listed) && listed.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var cap in listed.EnumerateArray())
                {
                    if (cap.ValueKind == System.Text.Json.JsonValueKind.String) caps.Add(cap.GetString()!);
                }
            }
            Api.ServerCaps = caps;
        }
        if (type is "welcome" or "ui" && json.TryGetProperty(type == "welcome" ? "ui" : "values", out var values) && values.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            if (type == "welcome") shared.Clear();
            foreach (var entry in values.EnumerateObject())
            {
                if (entry.Value.ValueKind == System.Text.Json.JsonValueKind.String) shared[entry.Name] = entry.Value.GetString()!;
                else shared.Remove(entry.Name);
            }
            uiChanged = true;
        }
        if (uiChanged) UiChanged?.Invoke();
        foreach (var ask in asks.ToList())
        {
            if (!ask.Match(type, json)) continue;
            asks.Remove(ask);
            ask.Done.TrySetResult(json);
        }
        Raw?.Invoke(type, json);
    }

    /// <summary>
    /// Sends a frame and waits for the answer of type <paramref name="reply"/> (or an <c>error</c> about
    /// <paramref name="requestType"/>, which throws). For the management screens' one-off questions.
    /// </summary>
    public async Task<System.Text.Json.JsonElement> Ask(string frame, string reply, string? requestType = null, Func<System.Text.Json.JsonElement, bool>? match = null, TimeSpan? timeout = null)
    {
        var done = new TaskCompletionSource<System.Text.Json.JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = ((Func<string, System.Text.Json.JsonElement, bool>)((type, json) =>
            (type == reply && (match is null || match(json)))
            || (type == "error" && requestType is not null && json.TryGetProperty("requestType", out var about) && about.GetString() == requestType)), done);
        ui.Post(() => asks.Add(entry));
        Send(frame);
        var wait = timeout ?? TimeSpan.FromSeconds(60);
        // On a slow link the same wait is five times longer; and a wait is only "no answer for
        // this long", not "this long in total": bytes still arriving mean the core is working.
        if (Socket.SlowLink) wait = TimeSpan.FromTicks(wait.Ticks * 5);
        using var stopWaiting = new CancellationTokenSource();
        // An overall cap on top of the quiet wait (B2): traffic that is not this answer (a stream in
        // another chat, say) must not hold a management screen's question open without end either.
        var cap = TimeSpan.FromTicks(wait.Ticks * 5);
        var finished = await Task.WhenAny(done.Task, Socket.WaitForSilence(wait, stopWaiting.Token), Task.Delay(cap, stopWaiting.Token)).ConfigureAwait(true);
        stopWaiting.Cancel();
        if (finished != done.Task && !done.Task.IsCompleted)
        {
            ui.Post(() => asks.Remove(entry));
            throw new TimeoutException(Loc.T("session.the_server_did_not_respond"));
        }
        var answer = done.Task.Result;
        if (answer.TryGetProperty("type", out var kind) && kind.GetString() == "error" && reply != "error")
        {
            throw new InvalidOperationException(answer.TryGetProperty("message", out var message) ? message.GetString() : Loc.T("common.failed"));
        }
        return answer;
    }

    public string AppVersion { get; }
    public MimiApi Api { get; }
    public MimiSocket Socket { get; }
    public string? Server => server;
    public string Username { get; private set; } = "";
    /// <summary>Signed in through the accounts gateway (username + password) rather than one core's token.</summary>
    public bool Gateway { get; private set; }
    public int CoreApi { get; private set; }
    /// <summary>The core can run one chat with another model than its agents'.</summary>
    public bool ChatModel { get; private set; }
    public SocketState State { get; private set; } = new SocketState.Idle();
    public IReadOnlyDictionary<string, AgentView> Agents => agents;
    public string DefaultAgent { get; private set; } = "";
    public IReadOnlyList<ChatView> Chats { get; private set; } = [];
    /// <summary>The core has sent the list in this sign-in: an empty one then means there are no chats.</summary>
    public bool ChatsLoaded { get; private set; }
    public IReadOnlySet<long> BusyChats => busy;
    public bool PcOnline { get; private set; }

    /// <summary>Everything still waiting for the user, from every chat.</summary>
    public AttentionBoard Attention { get; } = new();

    private readonly Dictionary<string, AgentView> agents = [];
    private readonly HashSet<long> busy = [];

    /// <summary>Every frame of the socket, on the UI thread, after the shared state above is updated.</summary>
    public event Action<ServerFrame>? Frame;
    /// <summary>What waits for the user (permission questions of any chat, the PC agent's questions at its own screen) changed.</summary>
    public event Action? AttentionChanged;
    public event Action<SocketState>? StateChanged;
    public event Action? ChatsChanged;
    public event Action? AgentsChanged;

    public void Begin(string serverAddress, string sessionToken, string username, bool gateway, int coreApi)
    {
        server = serverAddress;
        token = sessionToken;
        Username = username;
        Gateway = gateway;
        CoreApi = coreApi;
        Socket.Start();
    }

    /// <summary>Forgets the token and closes the socket (the caller ends the gateway session first).</summary>
    public void End()
    {
        Socket.Stop();
        token = null;
        Username = "";
        agents.Clear();
        busy.Clear();
        Chats = [];
        ChatsLoaded = false;
    }

    public string? Token => token;

    public void Send(string frame) => Socket.Send(frame);

    /// <summary>
    /// A frame that must not wait behind a big <c>welcome</c> or a chat-send: a stop, a cancel of one
    /// send, a permission answer (WP2b). Reconnects at once when the socket is down.
    /// </summary>
    public void Send(string frame, bool priority) => Socket.Send(frame, priority);

    public string AgentName(string name) => agents.TryGetValue(name, out var agent) ? agent.ShownName : name;

    public string ChatTitle(ChatView chat)
    {
        if (chat.Title.Length > 0) return chat.Title;
        var names = chat.AgentNames.Select(AgentName).ToList();
        return names.Count > 0 ? string.Join(", ", names) : Loc.T("session.chat", ("id", chat.Id));
    }

    private void OnState(SocketState next)
    {
        State = next;
        if (next is SocketState.Online online)
        {
            CoreApi = online.Welcome.Api;
            ChatModel = online.Welcome.ChatModel;
            busy.Clear();
            foreach (var id in online.Welcome.BusyChats) busy.Add(id);
            foreach (var summary in online.Welcome.AgentSummaries)
            {
                if (!agents.ContainsKey(summary.Name)) agents[summary.Name] = new AgentView(summary.Name, summary.DisplayName, summary.Description);
            }
            DefaultAgent = online.Welcome.DefaultAgent;
            // The minimum for the chat screens (realtime.md 2.1).
            Send(ClientFrames.Simple("agents-list"));
            Send(ClientFrames.Simple("chats-list"));
            AgentsChanged?.Invoke();
        }
        StateChanged?.Invoke(next);
    }

    private void OnFrame(ServerFrame frame)
    {
        if (Attention.Apply(frame)) AttentionChanged?.Invoke();
        switch (frame)
        {
            case ServerFrame.Agents list:
                agents.Clear();
                foreach (var agent in list.List) agents[agent.Name] = agent;
                if (!string.IsNullOrEmpty(list.DefaultAgent)) DefaultAgent = list.DefaultAgent!;
                AgentsChanged?.Invoke();
                break;
            case ServerFrame.Chats chats:
                Chats = chats.List;
                ChatsLoaded = true;
                ChatsChanged?.Invoke();
                break;
            case ServerFrame.Busy { ChatId: null }:
                busy.Clear();
                ChatsChanged?.Invoke();
                break;
            case ServerFrame.Busy one:
                if (one.Done) busy.Remove(one.ChatId!.Value);
                else busy.Add(one.ChatId!.Value);
                ChatsChanged?.Invoke();
                break;
            case ServerFrame.PcStatus pc:
                PcOnline = pc.Online;
                break;
            case ServerFrame.Welcome welcome:
                PcOnline = false;
                break;
        }
        Frame?.Invoke(frame);
    }

    public void Dispose() => Socket.Dispose();
}
