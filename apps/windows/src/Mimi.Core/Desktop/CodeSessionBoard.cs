using System.Text.Json.Nodes;
using Mimi.Core.Net;
using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>
/// The coding sessions of the Workspace window, as the core last sent them, and the requests that change them.
/// A session is not a chat: it never appears in <see cref="MimiSession.Chats"/>. The core sends the whole list
/// (archived sessions too) whenever one changes, so this keeps no state of its own beyond that list.
/// </summary>
public sealed class CodeSessionBoard
{
    private readonly MimiSession session;

    public CodeSessionBoard(MimiSession session)
    {
        this.session = session;
        session.Frame += OnFrame;
        session.StateChanged += state =>
        {
            if (state is SocketState.Online) Refresh();
            else if (state is SocketState.Idle) Clear();
        };
    }

    /// <summary>Every session, pinned first, then the newest first (the order the core sends).</summary>
    public IReadOnlyList<CodeSessionView> Sessions { get; private set; } = [];

    /// <summary>The core has sent the list in this sign-in: an empty one then means there are no sessions.</summary>
    public bool Loaded { get; private set; }

    public event Action? Changed;

    /// <summary>The core made the session that <see cref="Create"/> asked for.</summary>
    public event Action<CodeSessionView>? Created;

    /// <summary>The core refused a request about a session (a folder it may not use, bypass without a yes…): why.</summary>
    public event Action<string>? Failed;

    public CodeSessionView? Get(long id) => Sessions.FirstOrDefault(entry => entry.Id == id);

    /// <summary>The unattended jobs, newest first.</summary>
    public IReadOnlyList<CodeJobView> Jobs { get; private set; } = [];

    public void StopJob(string id) => session.Send(ClientFrames.Json("code-job-stop", new JsonObject { ["id"] = id }));

    public void ResumeJob(CodeJobView job)
    {
        var (tokens, usd) = job.More;
        session.Send(ClientFrames.Json("code-job-resume", new JsonObject { ["id"] = job.Id, ["addTokens"] = tokens, ["addUsd"] = usd }));
    }

    private void Clear()
    {
        if (!Loaded && Sessions.Count == 0 && Jobs.Count == 0) return;
        Sessions = [];
        Jobs = [];
        Loaded = false;
        Changed?.Invoke();
    }

    private void OnFrame(ServerFrame frame)
    {
        switch (frame)
        {
            case ServerFrame.CodeSessions list:
                Sessions = list.List;
                Loaded = true;
                Changed?.Invoke();
                break;
            case ServerFrame.CodeJobs jobs:
                Jobs = jobs.List;
                Changed?.Invoke();
                break;
            case ServerFrame.CodeSession made:
                Created?.Invoke(made.Session);
                break;
            case ServerFrame.Error { RequestType: { } request } error when request.StartsWith("code-session-", StringComparison.Ordinal) || request.StartsWith("code-job-", StringComparison.Ordinal):
                Failed?.Invoke(error.Code is null ? error.Message : $"[{error.Code}] {error.Message}");
                break;
        }
    }

    public void Refresh()
    {
        session.Send(ClientFrames.Simple("code-sessions-list"));
        session.Send(ClientFrames.Simple("code-jobs-list"));
    }

    /// <summary>Starts a session in <paramref name="folder"/> (a full path); the core refuses a folder it may not use.</summary>
    public void Create(string folder, string? title = null, string? mode = null, string? model = null, string? effort = null, long? parentId = null, bool confirm = false, IReadOnlyList<string>? extraFolders = null) =>
        session.Send(ClientFrames.Json("code-session-create", new JsonObject
        {
            ["extraFolders"] = extraFolders is { Count: > 0 } ? FolderArray(extraFolders) : null,
            // Bypass mode asks for the person's yes, given in a dialog before this is sent.
            ["confirm"] = confirm ? true : null,
            ["folder"] = folder,
            ["title"] = title,
            ["mode"] = mode,
            ["model"] = model,
            ["effort"] = effort,
            ["parentId"] = parentId,
        }));

    /// <summary>A copy of the session with its conversation, nested under it; <see cref="Created"/> says when it is there.</summary>
    public void Fork(long id) => session.Send(ClientFrames.CodeSessionFork(id));

    private static JsonArray FolderArray(IReadOnlyList<string> folders) => new(folders.Select(folder => (JsonNode)JsonValue.Create(folder)!).ToArray());

    /// <summary>Replaces the folders the session works in besides its project folder.</summary>
    public void SetExtraFolders(long id, IReadOnlyList<string> folders) => Update(id, patch => patch["extraFolders"] = FolderArray(folders));

    private void Update(long id, Action<JsonObject> fill)
    {
        var patch = new JsonObject { ["id"] = id };
        fill(patch);
        session.Send(ClientFrames.JsonKeepingNulls("code-session-update", patch));
    }

    public void Rename(long id, string title) => Update(id, patch => patch["title"] = title);
    /// <summary><paramref name="confirm"/> says the person agreed to bypass mode (the core refuses it otherwise).</summary>
    public void SetMode(long id, string mode, bool confirm = false) => Update(id, patch =>
    {
        patch["mode"] = mode;
        if (confirm) patch["confirm"] = true;
    });
    public void SetModel(long id, string model) => Update(id, patch => patch["model"] = model);
    public void SetEffort(long id, string effort) => Update(id, patch => patch["effort"] = effort);
    public void Pin(long id, bool on) => Update(id, patch => patch["pinned"] = on);
    public void Archive(long id, bool on) => Update(id, patch => patch["archived"] = on);
    public void MarkRead(long id) => Update(id, patch => patch["read"] = true);
    public void MarkUnread(long id) => Update(id, patch => patch["unread"] = true);

    /// <summary>Nests the session under <paramref name="parentId"/>, or at the top level when it is null.</summary>
    public void Nest(long id, long? parentId) => Update(id, patch => patch["parentId"] = parentId is { } parent ? JsonValue.Create(parent) : null);

    /// <summary>Moves the session (and what is nested under it) into a section of the user's own; empty takes it out.</summary>
    public void SetSection(long id, string section) => Update(id, patch => patch["section"] = section);

    public void Delete(long id) => session.Send(ClientFrames.Json("code-session-delete", new JsonObject { ["id"] = id }));
}
