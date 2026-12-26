using System.Diagnostics;
using System.Text.Json;

namespace Mimi.Core.Desktop;

/// <summary>A question of the PC agent before it changes something on this computer (MIMI_CONSENT_STDIO).</summary>
public sealed record ConsentRequest(string Id, string Tool, string Risk, string Summary, string Agent = "", ConsentJob? Job = null, ConsentRemember? Remember = null);

/// <summary>The box may offer "do not ask again": <c>command</c> with the folder it runs in, or <c>file</c> with the file.</summary>
public sealed record ConsentRemember(string Kind, string Target);

/// <summary>The person's answer; <see cref="Remember"/> is the tick, and only counts with a yes.</summary>
public readonly record struct ConsentAnswer(bool Allow, bool Remember = false)
{
    public static implicit operator ConsentAnswer(bool allow) => new(allow);
}

/// <summary>Something this computer no longer asks about; the tray takes it back.</summary>
public sealed record PcRemembered(string Id, string Kind, string Target);

/// <summary>The question is whether one coding job may work unattended (tool <c>job_open</c>).</summary>
public sealed record ConsentJob(string Title, string Folder, int Minutes);

/// <summary>A job this computer lets work unattended right now; the tray offers to stop it.</summary>
public sealed record PcJob(string JobId, string Title, string Folder, string ExpiresAt = "");

/// <summary>
/// The PC agent (packages/pc-agent) stays its own Node program: this app starts and stops it and shows
/// its state, as the Electron app did (remote.cjs startPcAgent). The token goes in through stdin, never
/// the environment; closing stdin stops the agent. The agent asks for consent on stdout lines that start
/// with <c>@@mimi-consent@@</c> and gets the answer back as a JSON line on stdin.
/// </summary>
public sealed class PcAgentHost(Func<PcAgentHost.Launch?> launch) : IDisposable
{
    public const string ConsentPrefix = "@@mimi-consent@@";
    /// <summary>The agent gave up on a question (nobody answered in time): the dialog must go and no answer is sent.</summary>
    public const string CancelPrefix = "@@mimi-consent-cancel@@";
    /// <summary>The jobs that may work unattended changed: the whole list follows.</summary>
    public const string JobsPrefix = "@@mimi-jobs@@";
    /// <summary>What is allowed without asking changed: the whole list follows.</summary>
    public const string RememberedPrefix = "@@mimi-remembered@@";

    /// <summary>What to run: node and the agent's main.ts, with the token and the environment.</summary>
    public sealed record Launch(string Node, string Entry, string Token, IReadOnlyDictionary<string, string> Environment);

    private readonly object gate = new();
    private Process? process;
    private bool stopping;
    private TimeSpan retry = TimeSpan.FromSeconds(2);
    private CancellationTokenSource? restart;

    public string Status { get; private set; } = Loc.T("common.off");
    public bool Running => process is not null;

    public event Action<string>? StatusChanged;
    /// <summary>Answer with <see cref="Answer"/>; no answer is a "no" once the agent gives up.</summary>
    public event Action<ConsentRequest>? Consent;
    /// <summary>The agent no longer waits for the answer to this question: close its dialog.</summary>
    public event Action<string>? ConsentCancelled;
    /// <summary>The jobs that may work unattended on this computer right now.</summary>
    public IReadOnlyList<PcJob> Jobs { get; private set; } = [];
    public event Action? JobsChanged;
    /// <summary>What this computer allows without asking, as the agent last said.</summary>
    public IReadOnlyList<PcRemembered> Remembered { get; private set; } = [];
    public event Action? RememberedChanged;
    /// <summary>A reply to <see cref="TurnSend"/>, or word that a turn's record changed.</summary>
    public event Action<TurnReply>? TurnReplied;

    /// <summary>A request from <see cref="TurnUndo.Request"/>; false when the agent is not running.</summary>
    public bool TurnSend(object request)
    {
        if (!Running) return false;
        Send(request);
        return true;
    }

    /// <summary>The variables the agent runs with: only what a shell needs, plus where to connect (remote.cjs).</summary>
    public static Dictionary<string, string> AgentEnvironment(
        string coreWsUrl,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> apps,
        bool shell,
        string browserProfile,
        IReadOnlyDictionary<string, string?> current,
        string? geckodriverPath = null,
        string? browserEngine = null,
        string? allowedFile = null,
        string? undoDir = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "PATH", "SystemRoot", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "HOMEDRIVE", "HOMEPATH", "USERNAME", "COMPUTERNAME", "PATHEXT", "ComSpec", "ProgramFiles", "ProgramFiles(x86)", "ProgramData" })
        {
            if (current.TryGetValue(name, out var value) && value is not null) env[name] = value;
        }
        if (current.TryGetValue("USERPROFILE", out var home) && home is not null) env["HOME"] = home;
        env["MIMI_TOKEN_STDIN"] = "1";
        env["MIMI_CONSENT_STDIO"] = "1";
        env["MIMI_PC_SHELL"] = shell ? "1" : "0";
        env["MIMI_CORE_URL"] = coreWsUrl;
        env["ALLOWED_DIRS"] = string.Join(';', folders);
        env["MIMI_ALLOWED_APPS"] = string.Join(';', apps);
        env["MIMI_BROWSER_PROFILE"] = browserProfile;
        if (geckodriverPath is not null) env["MIMI_GECKODRIVER_PATH"] = geckodriverPath;
        if (browserEngine is not null) env["MIMI_BROWSER_ENGINE"] = browserEngine;
        // Where "do not ask again" is kept; without it the box has no such tick.
        if (allowedFile is not null) env["MIMI_PC_ALLOWED_FILE"] = allowedFile;
        // Where the agent keeps what a turn changed, for undo; without it nothing is kept.
        if (undoDir is not null) env["MIMI_PC_UNDO_DIR"] = undoDir;
        // No MIMI_BROWSER_PATH: without the Electron shell the agent drives the Edge or Chrome it finds.
        env["MIMI_PC_NAME"] = $"{Environment.UserName}@{Environment.MachineName}";
        return env;
    }

    /// <summary>The line the agent writes once it reached the core.</summary>
    public static bool IsConnected(string line) =>
        line.Contains("connected to ", StringComparison.Ordinal) && !line.Contains("disconnected", StringComparison.Ordinal);

    /// <summary>What one line of the agent's output means for its status; null = nothing to show.</summary>
    public static string? StatusOf(string line) =>
        IsConnected(line) ? Loc.T("common.connected")
        : line.Contains("rejected the token", StringComparison.Ordinal) ? Loc.T("pc.refused_by_the_server")
        : line.Contains("disconnected", StringComparison.Ordinal) ? Loc.T("pc.dropped_reconnecting")
        : null;

    public static ConsentRequest? ParseConsent(string line)
    {
        if (!line.StartsWith(ConsentPrefix, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line[ConsentPrefix.Length..]);
            var root = json.RootElement;
            if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return null;
            string Text(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            ConsentJob? job = null;
            if (root.TryGetProperty("job", out var asked) && asked.ValueKind == JsonValueKind.Object)
            {
                string Field(string key) => asked.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                job = new ConsentJob(Field("title"), Field("folder"), asked.TryGetProperty("minutes", out var minutes) && minutes.TryGetInt32(out var whole) ? whole : 0);
            }
            ConsentRemember? remember = null;
            if (root.TryGetProperty("remember", out var offered) && offered.ValueKind == JsonValueKind.Object)
            {
                string Field(string key) => offered.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                if (Field("kind") is "command" or "file" && Field("target").Length > 0) remember = new ConsentRemember(Field("kind"), Field("target"));
            }
            return new ConsentRequest(id.GetString()!, Text("tool"), Text("risk"), Text("summary"), Text("agent"), job, remember);
        }
        catch (JsonException)
        {
            // a malformed line can only be a bug; no action is safer than a guess
            return null;
        }
    }

    /// <summary>The id of the question the agent took back, or null when the line is not a cancel.</summary>
    public static string? ParseCancel(string line)
    {
        if (!line.StartsWith(CancelPrefix, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line[CancelPrefix.Length..]);
            return json.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The list on a jobs line, or null when the line is not one.</summary>
    public static IReadOnlyList<PcJob>? ParseJobs(string line)
    {
        if (!line.StartsWith(JobsPrefix, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line[JobsPrefix.Length..]);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return null;
            var jobs = new List<PcJob>();
            foreach (var item in json.RootElement.EnumerateArray())
            {
                string Text(string key) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                if (Text("jobId").Length > 0) jobs.Add(new PcJob(Text("jobId"), Text("title"), Text("folder"), Text("expiresAt")));
            }
            return jobs;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The list on a "remembered" line, or null when the line is not one.</summary>
    public static IReadOnlyList<PcRemembered>? ParseRemembered(string line)
    {
        if (!line.StartsWith(RememberedPrefix, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line[RememberedPrefix.Length..]);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return null;
            var entries = new List<PcRemembered>();
            foreach (var item in json.RootElement.EnumerateArray())
            {
                string Text(string key) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                if (Text("id").Length > 0) entries.Add(new PcRemembered(Text("id"), Text("kind"), Text("target")));
            }
            return entries;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SetRemembered(IReadOnlyList<PcRemembered> entries)
    {
        if (entries.Count == 0 && Remembered.Count == 0) return;
        Remembered = entries;
        RememberedChanged?.Invoke();
    }

    /// <summary>Asks again about one entry, or about all of them (<paramref name="id"/> null).</summary>
    public void Forget(string? id) => Send(new { type = "forget-remembered", id, all = id is null });

    private void SetJobs(IReadOnlyList<PcJob> jobs)
    {
        if (jobs.Count == 0 && Jobs.Count == 0) return;
        Jobs = jobs;
        JobsChanged?.Invoke();
    }

    /// <summary>The stop button: this computer takes the job's permission away at once.</summary>
    public void StopJob(string jobId) => Send(new { type = "job-stop", jobId });

    private void SetStatus(string text)
    {
        Status = text;
        StatusChanged?.Invoke(text);
    }

    public void Start()
    {
        lock (gate)
        {
            if (process is not null) return;
            restart?.Cancel();
            stopping = false;
        }
        var what = launch();
        if (what is null)
        {
            SetStatus(Loc.T("pc.no_usable_folder"));
            return;
        }
        if (Programs.Resolve(what.Node) is not { } node)
        {
            SetStatus(Loc.T("pc.could_not_start_was_not_found", ("node", what.Node)));
            return;
        }
        var start = new ProcessStartInfo(node, [what.Entry])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(what.Entry)!,
        };
        start.Environment.Clear();
        foreach (var (name, value) in what.Environment) start.Environment[name] = value;
        Process child;
        try
        {
            child = Process.Start(start)!;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus(Loc.T("pc.could_not_start", ("message", error.Message)));
            return;
        }
        lock (gate) process = child;
        SetStatus(Loc.T("common.connecting"));
        child.StandardInput.AutoFlush = true;
        // stdin stays open: closing it stops the agent.
        child.StandardInput.WriteLine(what.Token);
        child.EnableRaisingEvents = true;
        child.OutputDataReceived += (_, line) =>
        {
            if (line.Data is null) return;
            if (ParseConsent(line.Data) is { } request) Consent?.Invoke(request);
            else if (ParseCancel(line.Data) is { } cancelled) ConsentCancelled?.Invoke(cancelled);
            else if (ParseJobs(line.Data) is { } jobs) SetJobs(jobs);
            else if (ParseRemembered(line.Data) is { } remembered) SetRemembered(remembered);
            else if (TurnUndo.Parse(line.Data) is { } turn) TurnReplied?.Invoke(turn);
            else if (StatusOf(line.Data) is { } status)
            {
                // From the line itself: the status is words in the app's language.
                if (IsConnected(line.Data)) retry = TimeSpan.FromSeconds(2);
                SetStatus(status);
            }
        };
        child.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not null && StatusOf(line.Data) is { } status) SetStatus(status);
        };
        child.Exited += (_, _) => OnExit(child);
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
    }

    private void OnExit(Process child)
    {
        bool again;
        TimeSpan wait;
        CancellationToken cancel;
        lock (gate)
        {
            if (!ReferenceEquals(process, child)) return;
            process = null;
            again = !stopping;
            wait = retry;
            retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
            restart = new CancellationTokenSource();
            cancel = restart.Token;
        }
        child.Dispose();
        SetJobs([]); // grants live in the agent's memory only
        SetRemembered([]); // the agent says the list again when it starts
        if (!again)
        {
            SetStatus(Loc.T("common.off"));
            return;
        }
        SetStatus(Loc.T("pc.stopped_starting_again"));
        _ = Task.Delay(wait, cancel).ContinueWith(task =>
        {
            if (!task.IsCanceled) Start();
        }, TaskScheduler.Default);
    }

    /// <summary>The user's answer to a consent question.</summary>
    public void Answer(string id, ConsentAnswer answer) =>
        Send(new { type = "consent-response", id, allow = answer.Allow, remember = answer.Allow && answer.Remember });

    private void Send(object message)
    {
        Process? child;
        lock (gate) child = process;
        try
        {
            child?.StandardInput.WriteLine(JsonSerializer.Serialize(message));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // the agent is gone; its tool call fails anyway
        }
    }

    /// <summary>Stops the agent at once; it closes its browser on the way out (a few seconds at most).</summary>
    public async Task Stop()
    {
        Process? child;
        lock (gate)
        {
            stopping = true;
            restart?.Cancel();
            child = process;
        }
        if (child is null)
        {
            SetStatus(Loc.T("common.off"));
            return;
        }
        try
        {
            child.StandardInput.Close();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
        }
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await child.WaitForExitAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        }
        SetJobs([]);
        SetRemembered([]);
        SetStatus(Loc.T("common.off"));
    }

    public void Dispose() => _ = Stop();
}
