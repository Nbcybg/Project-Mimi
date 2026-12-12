using Mimi.Core.Protocol;

namespace Mimi.Core.Chat;

/// <summary>
/// What the person has chosen on one question card so far. It lives outside the view, so a card drawn again
/// (the next event of the turn, a recycled row) keeps the open tab, the picks and the typed words.
/// </summary>
public sealed class QuestionDraft
{
    private readonly HashSet<string>[] picked;
    private readonly string[] other;

    public QuestionDraft(QuestionRequest request)
    {
        Request = request;
        picked = request.QuestionList.Select(_ => new HashSet<string>(StringComparer.Ordinal)).ToArray();
        other = request.QuestionList.Select(_ => "").ToArray();
    }

    public QuestionRequest Request { get; }

    /// <summary>The same picks, not yet sent. A new object, so the card is drawn again with Send usable.</summary>
    internal QuestionDraft Unsent()
    {
        var copy = new QuestionDraft(Request) { Tab = Tab };
        for (var at = 0; at < Count; at++)
        {
            copy.picked[at].UnionWith(picked[at]);
            copy.other[at] = other[at];
        }
        return copy;
    }

    public int Count => other.Length;

    /// <summary>The tab on show.</summary>
    public int Tab { get; set; }

    /// <summary>The answers went to the core; the card waits for it to take it away.</summary>
    public bool Sent { get; set; }

    public bool IsPicked(int at, string label) => picked[at].Contains(label);

    public string Other(int at) => other[at];

    /// <summary>Picks or unpicks an option. Where only one may be picked it replaces the others and the typed words.</summary>
    public void Pick(int at, string label, bool on)
    {
        if (!on)
        {
            picked[at].Remove(label);
            return;
        }
        if (!Request.QuestionList[at].MultiSelect)
        {
            picked[at].Clear();
            other[at] = "";
        }
        picked[at].Add(label);
    }

    /// <summary>The person's own words. Where only one answer may be given they replace the pick.</summary>
    public void Type(int at, string text)
    {
        other[at] = text;
        if (!Request.QuestionList[at].MultiSelect && text.Trim().Length > 0) picked[at].Clear();
    }

    public bool Answered(int at) => picked[at].Count > 0 || other[at].Trim().Length > 0;

    public bool CanSubmit => !Sent && Count > 0 && Enumerable.Range(0, Count).All(Answered);

    /// <summary>One answer per question, the picks in the order they were offered.</summary>
    public IReadOnlyList<QuestionAnswer> Answers() =>
        Request.QuestionList.Select((question, at) => new QuestionAnswer(
            question.OptionList.Select(option => option.Label).Where(picked[at].Contains).ToList(),
            other[at].Trim() is { Length: > 0 } words ? words : null)).ToList();
}

/// <summary>The drafts of the open questions, one per request id.</summary>
public sealed class QuestionDrafts
{
    private readonly Dictionary<string, QuestionDraft> byId = new(StringComparer.Ordinal);

    public QuestionDraft For(QuestionRequest request)
    {
        if (!byId.TryGetValue(request.Id, out var draft)) byId[request.Id] = draft = new QuestionDraft(request);
        return draft;
    }

    public void Forget(string requestId) => byId.Remove(requestId);

    /// <summary>
    /// A new connection: a card still open means its answer may have gone into the dead one, so it can be sent again.
    /// (Answering twice is harmless: the core only takes the first.)
    /// </summary>
    public void Reconnected()
    {
        foreach (var (id, draft) in byId.Where(entry => entry.Value.Sent).ToList()) byId[id] = draft.Unsent();
    }
}
