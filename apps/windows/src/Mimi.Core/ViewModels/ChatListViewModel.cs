using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mimi.Core.Protocol;

namespace Mimi.Core.ViewModels;

public sealed record ChatRow(long Id, string Title, string Preview, string When, bool Unread, bool Busy, bool Group, string? Avatar, string Initial,
    string Section = "", bool IsHeader = false)
{
    public override string ToString() => IsHeader ? Section : $"{Title}{(Unread ? $" — {Loc.T("common.unread")}" : "")}{(Busy ? $" — {Loc.T("common.replying")}" : "")}";
}

public sealed record AgentChoice(string Name, string Shown, string Description)
{
    public override string ToString() => Description.Length > 0 ? $"{Shown} — {Description}" : Shown;
}

/// <summary>The list of chats (realtime.md 4): direct and group tabs, unread, typing, and a new chat with an agent.</summary>
public sealed partial class ChatListViewModel : ObservableObject
{
    private readonly MimiSession session;

    public ChatListViewModel(MimiSession session)
    {
        this.session = session;
        session.ChatsChanged += Refresh;
        session.StateChanged += _ => Refresh();
        session.AgentsChanged += () =>
        {
            Refresh();
            Agents.Clear();
            // The Overseer is the setup helper, not a normal chat partner (the web's renderAgents hides it too).
            foreach (var agent in session.Agents.Values.Where(agent => agent.Name != "overseer").OrderBy(agent => agent.Name != session.DefaultAgent).ThenBy(agent => agent.ShownName))
            {
                Agents.Add(new AgentChoice(agent.Name, agent.ShownName, agent.Description));
            }
            OnPropertyChanged(nameof(HasAgents));
        };
        session.Frame += frame =>
        {
            // chat-create answers this socket with the chat's history: open it.
            if (frame is ServerFrame.ChatHistory history && waitingFor is not null && history.Chat.AgentNames.Contains(waitingFor))
            {
                waitingFor = null;
                OpenRequested?.Invoke(history.Chat.Id);
            }
            else if (frame is ServerFrame.ChatHistory group && waitingGroup is not null && group.Chat.Kind == "group" && group.Chat.AgentNames.SequenceEqual(waitingGroup))
            {
                waitingGroup = null;
                ShowingDirect = false;
                OpenRequested?.Invoke(group.Chat.Id);
            }
        };
    }

    public ObservableCollection<ChatRow> Rows { get; } = [];
    public ObservableCollection<AgentChoice> Agents { get; } = [];
    public bool HasAgents => Agents.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingGroups))]
    private bool showingDirect = true;

    public bool ShowingGroups => !ShowingDirect;

    [ObservableProperty]
    private bool empty;

    /// <summary>The first-job cards: only once the core has said there is no one-to-one chat.</summary>
    [ObservableProperty]
    private bool showJobs;

    /// <summary>Why the list is empty when it is not the time for the cards ("" = nothing to say).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyNote))]
    private string emptyNote = "";

    public bool HasEmptyNote => EmptyNote.Length > 0;

    private string? waitingFor;

    /// <summary>The screen opens this chat.</summary>
    public event Action<long>? OpenRequested;

    partial void OnShowingDirectChanged(bool value) => Refresh();

    public static string When(string? iso, DateTimeOffset now)
    {
        if (iso is null || !DateTimeOffset.TryParse(iso, out var at)) return "";
        var local = at.ToLocalTime();
        if (local.Date == now.ToLocalTime().Date) return local.ToString("HH:mm");
        if (local.Year == now.Year) return local.ToString("d MMM", Loc.Culture);
        return local.ToString("d MMM yy", Loc.Culture);
    }

    public void Refresh()
    {
        var now = DateTimeOffset.Now;
        var rows = session.Chats
            .Where(chat => (chat.Kind == "group") != ShowingDirect)
            .OrderByDescending(chat => chat.LastMessageAt ?? "")
            .Select(chat =>
            {
                var agent = chat.AgentNames.Count > 0 && session.Agents.TryGetValue(chat.AgentNames[0], out var found) ? found : null;
                var title = session.ChatTitle(chat);
                var folder = agent?.WorkingFolder.Trim() ?? "";
                var section = folder.Length > 0
                    ? $"{Loc.T("chatlist.section_project")}: {Path.GetFileName(folder.TrimEnd('\\', '/'))}"
                    : Loc.T("chatlist.section_other");
                return new ChatRow(
                    chat.Id,
                    title,
                    // Never a blank line: no message yet, or a last one with no words (files only).
                    MessageFormat.Preview(chat.Preview, 90) is { Length: > 0 } preview ? preview
                        : Loc.T(chat.LastMessageAt is null ? "chatlist.no_messages" : "chatlist.attachment_only"),
                    When(chat.LastMessageAt, now),
                    chat.Unread,
                    session.BusyChats.Contains(chat.Id),
                    chat.Kind == "group",
                    agent?.Avatar is { } stamp ? Net.MimiApi.AgentImagePath(agent.Name, "avatar", stamp) : null,
                    MessageFormat.Initial(title),
                    section);
            })
            .OrderBy(row => row.Section)
            .ToList();
        // Headers are rows too, so the ListView keeps one ItemsSource and its scroll position.
        // One section only: no header (the list stays exactly as it was before grouping).
        if (rows.Select(row => row.Section).Distinct().Count() > 1)
        {
            var grouped = new List<ChatRow>();
            string? sectionNow = null;
            foreach (var row in rows)
            {
                if (row.Section != sectionNow)
                {
                    grouped.Add(new ChatRow(0, row.Section, "", "", false, false, false, null, "", row.Section, true));
                    sectionNow = row.Section;
                }
                grouped.Add(row);
            }
            rows = grouped;
        }
        // Replace in place so the list keeps its scroll and selection.
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < Rows.Count)
            {
                if (Rows[i] != rows[i]) Rows[i] = rows[i];
            }
            else
            {
                Rows.Add(rows[i]);
            }
        }
        while (Rows.Count > rows.Count) Rows.RemoveAt(Rows.Count - 1);
        Empty = Rows.Count == 0;
        var known = session.ChatsLoaded && session.State is Net.SocketState.Online;
        ShowJobs = Empty && known && ShowingDirect;
        EmptyNote = !Empty || ShowJobs ? ""
            : !known ? Loc.T("chatlist.connecting_the_chats_show_once_connected")
            : Loc.T("chatlist.no_group_chat_yet_press_and");
    }

    [RelayCommand]
    public void ShowDirect() => ShowingDirect = true;

    [RelayCommand]
    public void ShowGroups() => ShowingDirect = false;

    /// <summary>Starts (or reopens: one direct chat per agent) the chat with an agent.</summary>
    [RelayCommand]
    public void NewChat(string agent)
    {
        var existing = session.Chats.FirstOrDefault(chat => chat.Kind == "direct" && chat.AgentNames.Count == 1 && chat.AgentNames[0] == agent);
        if (existing is not null)
        {
            OpenRequested?.Invoke(existing.Id);
            return;
        }
        waitingFor = agent;
        session.Send(ClientFrames.ChatCreateDirect(agent));
    }

    private IReadOnlyList<string>? waitingGroup;

    /// <summary>A group chat: at least two agents, the first answers when nobody is addressed.</summary>
    public string? NewGroup(string title, IReadOnlyList<string> agents)
    {
        if (agents.Count < 2) return Loc.T("chatlist.a_group_needs_at_least_2");
        waitingGroup = agents;
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["kind"] = "group",
            ["agents"] = new System.Text.Json.Nodes.JsonArray(agents.Select(agent => (System.Text.Json.Nodes.JsonNode?)agent).ToArray()),
        };
        if (title.Trim().Length > 0) json["title"] = title.Trim();
        session.Send(ClientFrames.Json("chat-create", json));
        return null;
    }
}
