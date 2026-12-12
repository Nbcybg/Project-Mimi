namespace Mimi.Core.Desktop;

/// <summary>
/// One topic of the in-app guide (Views/HelpView in the Windows app): its words in the language on
/// screen, the page it belongs to (<see cref="GoTo"/>, a key the app routes) and the topics beside it.
/// The words are catalog keys (Strings/th.json, en.json), one title/body/tip per topic, so the guide
/// follows the language like every other screen.
/// </summary>
/// <param name="Id">Stable slug ("start", "workflows", …): the header ? button and related-topic buttons open topics by it.</param>
/// <param name="Title">The topic's heading.</param>
/// <param name="Body">Paragraphs separated by a blank line; a line starting with "•" is one item.</param>
/// <param name="Tip">One practical sentence shown in its own box, or null.</param>
/// <param name="GoTo">A page key for the app ("settings", "hub:models", "agents", …), or null when there is no single page.</param>
/// <param name="Related">Topic ids shown as buttons under the body.</param>
public sealed record HelpTopic(string Id, string Title, string Body, string? Tip, string? GoTo, IReadOnlyList<string> Related);

/// <summary>
/// The user guide of the Windows app (คู่มือผู้ใช้): the same ground as docs/user-guide.md, shortened to
/// what the screens on this platform do. Built per language (<see cref="PerLanguage{T}"/>), never frozen.
/// </summary>
public static class HelpCatalog
{
    private static readonly PerLanguage<IReadOnlyList<HelpTopic>> wordsTopics = new(() =>
    [
        new("start", Loc.T("help.start_title"), Loc.T("help.start_body"), Loc.T("help.start_tip"), "setup", ["connect", "hub_models"]),
        new("connect", Loc.T("help.connect_title"), Loc.T("help.connect_body"), Loc.T("help.connect_tip"), null, ["safety", "start"]),
        new("chats", Loc.T("help.chats_title"), Loc.T("help.chats_body"), Loc.T("help.chats_tip"), "chats", ["chat", "alerts"]),
        new("chat", Loc.T("help.chat_title"), Loc.T("help.chat_body"), Loc.T("help.chat_tip"), null, ["sessions", "chats"]),
        new("sessions", Loc.T("help.sessions_title"), Loc.T("help.sessions_body"), Loc.T("help.sessions_tip"), "settings", ["chat", "settings"]),
        new("agents", Loc.T("help.agents_title"), Loc.T("help.agents_body"), Loc.T("help.agents_tip"), "agents", ["hub_models", "overseer"]),
        new("hub_models", Loc.T("help.hub_models_title"), Loc.T("help.hub_models_body"), Loc.T("help.hub_models_tip"), "hub:models", ["agents", "settings"]),
        new("hub", Loc.T("help.hub_title"), Loc.T("help.hub_body"), Loc.T("help.hub_tip"), "hub", ["workflows", "safety"]),
        new("workflows", Loc.T("help.workflows_title"), Loc.T("help.workflows_body"), Loc.T("help.workflows_tip"), "workflows", ["hub", "safety"]),
        new("workspace", Loc.T("help.workspace_title"), Loc.T("help.workspace_body"), Loc.T("help.workspace_tip"), "workspace", ["safety", "chat"]),
        new("overseer", Loc.T("help.overseer_title"), Loc.T("help.overseer_body"), Loc.T("help.overseer_tip"), "overseer", ["agents", "hub"]),
        new("alerts", Loc.T("help.alerts_title"), Loc.T("help.alerts_body"), Loc.T("help.alerts_tip"), "inbox", ["chats", "settings"]),
        new("settings", Loc.T("help.settings_title"), Loc.T("help.settings_body"), Loc.T("help.settings_tip"), "settings", ["safety", "sessions"]),
        new("safety", Loc.T("help.safety_title"), Loc.T("help.safety_body"), Loc.T("help.safety_tip"), "settings", ["connect", "workspace"]),
    ]);

    /// <summary>Every topic of the guide, in reading order, in the language on screen.</summary>
    public static IReadOnlyList<HelpTopic> Topics => wordsTopics.Value;

    /// <summary>The topic with this id, or null.</summary>
    public static HelpTopic? ById(string id) => Topics.FirstOrDefault(topic => topic.Id == id);

    /// <summary>Topics whose title, body or tip contain the (trimmed) query, case-insensitively; an empty query is all of them.</summary>
    public static IReadOnlyList<HelpTopic> Search(string query)
    {
        var needle = query.Trim();
        if (needle.Length == 0) return Topics;
        return Topics.Where(topic =>
            topic.Title.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || topic.Body.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || (topic.Tip?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
    }
}
