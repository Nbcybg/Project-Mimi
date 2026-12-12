using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>One thing waiting for the user: a tool asking permission in some chat, or the PC agent asking at the PC's own screen.</summary>
public sealed record AttentionItem(
    string Id,
    bool AtPc,
    string Agent,
    long? ChatId,
    string Summary,
    string Tool,
    DateTimeOffset? ExpiresAt = null,
    string? PcName = null,
    string Risk = "",
    /// <summary>What the tool was given, shortened: what a person reads before saying yes.</summary>
    string Detail = "",
    /// <summary>A sign-in wait (WP5 5e): the page the window opened. Empty on every other kind of item.</summary>
    string Url = "")
{
    /// <summary>Background work: no chat has a card for it, so it is answered where it is shown.</summary>
    public bool AnsweredHere => !AtPc && ChatId is null;
    /// <summary>A sign-in the agent asked for: answered from any device, straight on the bar.</summary>
    public bool IsLogin => Url.Length > 0;
}

/// <summary>
/// Everything still waiting for the user, from every chat (the web's bar above the message box): a card is only drawn in its own
/// chat, but the question names the agent and the chat, so there is no reason to hide it from the others. Plus the questions the
/// PC agent put on the computer's own screen, which only someone at that screen can answer.
/// </summary>
public sealed class AttentionBoard
{
    private readonly OrderedDictionary<string, AttentionItem> permissions = [];
    private readonly OrderedDictionary<string, AttentionItem> consents = [];
    private readonly OrderedDictionary<string, AttentionItem> logins = [];

    /// <summary>The PC's questions first (nothing else can answer them), then its sign-in waits, then the permissions, each oldest first.</summary>
    public IReadOnlyList<AttentionItem> Items => [.. consents.Values, .. logins.Values, .. permissions.Values];

    /// <summary>
    /// The order the bar shows them in, as it only has room for a few: the PC's questions, then those that can be
    /// answered nowhere but on the bar (background work, sign-in waits), then the chats'.
    /// </summary>
    public IReadOnlyList<AttentionItem> BarItems => Items.OrderBy(item => item.AtPc ? 0 : item.AnsweredHere || item.IsLogin ? 1 : 2).ToList();

    public bool Any => consents.Count > 0 || logins.Count > 0 || permissions.Count > 0;

    /// <summary>Applies one frame; true when what is waiting changed.</summary>
    public bool Apply(ServerFrame frame)
    {
        switch (frame)
        {
            case ServerFrame.Welcome welcome:
            {
                // A new connection starts from what the core says is still open.
                var changed = Any || welcome.PendingPermissions.Count > 0 || welcome.PcConsents is { Count: > 0 } || welcome.PcLogins is { Count: > 0 };
                permissions.Clear();
                consents.Clear();
                logins.Clear();
                foreach (var request in welcome.PendingPermissions) AddPermission(request, request.ChatId);
                foreach (var view in welcome.PcConsents ?? []) AddConsent(view);
                foreach (var view in welcome.PcLogins ?? []) AddLogin(view);
                return changed;
            }
            case ServerFrame.ChatEvent chat:
                return ApplyEvent(chat.Event, chat.ChatId);
            case ServerFrame.Background background:
                return ApplyEvent(background.Event, null);
            case ServerFrame.PermissionResolved resolved:
                return permissions.Remove(resolved.RequestId);
            case ServerFrame.PcConsent waiting:
                AddConsent(waiting.Request);
                return true;
            case ServerFrame.PcConsentDone done:
                return consents.Remove(done.Id);
            case ServerFrame.PcLogin login:
                AddLogin(login.Request);
                return true;
            case ServerFrame.PcLoginDone done:
                return logins.Remove(done.Id);
            case ServerFrame.PcStatus { Online: false }:
                var had = consents.Count > 0 || logins.Count > 0;
                consents.Clear();
                logins.Clear();
                return had;
            default:
                return false;
        }
    }

    private bool ApplyEvent(AgentEvent ev, long? chatId)
    {
        switch (ev)
        {
            case AgentEvent.Permission permission:
                AddPermission(permission.Request, chatId ?? permission.Request.ChatId);
                return true;
            case AgentEvent.PermissionDecision decision:
                return permissions.Remove(decision.RequestId);
            case AgentEvent.Activity activity:
                return ApplyEvent(activity.Event, chatId);
            default:
                return false;
        }
    }

    private void AddPermission(PermissionRequest request, long? chatId) =>
        permissions[request.Id] = new AttentionItem(request.Id, false, request.Agent, chatId, request.Summary.Length > 0 ? request.Summary : request.Tool, request.Tool,
            Risk: request.Risk, Detail: ChatTimeline.PreviewOf(request.Input));

    private void AddConsent(PcConsentView view) =>
        consents[view.Id] = new AttentionItem(
            view.Id,
            true,
            view.Agent,
            view.ChatId,
            view.Summary.Length > 0 ? view.Summary : view.Tool,
            view.Tool,
            DateTimeOffset.TryParse(view.ExpiresAt, out var expires) ? expires : null,
            view.PcName);

    /// <summary>A sign-in wait: answered on the bar (finished / cancel); the password itself is only ever typed in the PC's window.</summary>
    private void AddLogin(PcLoginView view) =>
        logins[view.Id] = new AttentionItem(
            view.Id,
            false,
            view.Agent,
            view.ChatId,
            view.Url,
            "browser_request_login",
            DateTimeOffset.TryParse(view.ExpiresAt, out var expires) ? expires : null,
            view.PcName,
            Risk: "network",
            Detail: view.Reason,
            Url: view.Url);
}
