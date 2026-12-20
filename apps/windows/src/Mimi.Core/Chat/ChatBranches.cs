using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>A branch leaving the conversation line: a session forked from the open one.</summary>
/// <param name="At">How many of the open session's loaded user messages were written when it was forked (0 = before all of them).</param>
/// <param name="SessionId">The session it goes on in (pressing it opens that).</param>
/// <param name="Title">Its name, for the tooltip.</param>
/// <param name="Below">How many sessions are nested under it (shown as +N).</param>
public sealed record ChatBranch(int At, long SessionId, string Title, int Below);

/// <summary>
/// The branches of a session for the rail beside the chat: its direct forks, placed where they left it.
/// A fork copies the conversation as it stands, so the user messages already written place it on the rail
/// (a pause between them changes nothing, which a share of clock time did).
/// </summary>
public static class ChatBranches
{
    public static IReadOnlyList<ChatBranch> Of(IReadOnlyList<ChatMessageView> messages, IReadOnlyList<CodeSessionView> sessions, long parentId)
    {
        var users = messages
            .Where(message => message.Role == "user")
            .Select(message => DateTimeOffset.TryParse(message.CreatedAt, out var at) ? at : (DateTimeOffset?)null)
            .Where(at => at is not null)
            .Select(at => at!.Value)
            .Order()
            .ToList();
        var byParent = sessions.ToLookup(session => session.ParentId);
        return sessions
            .Where(session => session.ParentId == parentId)
            .OrderBy(session => session.CreatedAt, StringComparer.Ordinal)
            .Select(session =>
            {
                // Nothing written yet: a fork of an empty session leaves at the start.
                var at = 0;
                if (users.Count > 0)
                {
                    // A fork whose time cannot be read leaves at the end.
                    at = users.Count;
                    if (DateTimeOffset.TryParse(session.CreatedAt, out var made))
                        at = users.Count(when => when <= made); // the same moment counts as written before
                }
                return new ChatBranch(at, session.Id, session.Title, Below(byParent, session.Id));
            })
            .ToList();
    }

    private static int Below(ILookup<long?, CodeSessionView> byParent, long id) =>
        byParent[id].Sum(child => 1 + Below(byParent, child.Id));
}
