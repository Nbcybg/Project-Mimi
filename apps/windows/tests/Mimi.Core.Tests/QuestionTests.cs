using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

public class QuestionTests
{
    private const string Request = """
        {"id":"q1","thread":"code:5","agent":"code-5","chatId":3,"codeId":5,"questions":[
          {"header":"DB","question":"Which database?","options":[{"label":"SQLite","description":"one file"},{"label":"Postgres"}]},
          {"header":"Lang","question":"Which languages?","options":[{"label":"Thai"},{"label":"English"}],"multiSelect":true}]}
        """;

    private const string EventFrame = """{"type":"code-event","id":5,"agent":"code-5","event":{"type":"question-request","request":""" + Request + "}}";

    private static QuestionRequest Asked() =>
        ((AgentEvent.Question)((ServerFrame.CodeEvent)FrameParser.Parse(
            EventFrame)).Event).Request;

    private static ServerFrame Welcome() =>
        FrameParser.Parse($$"""{"type":"welcome","agents":[],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"pendingQuestions":[{{Request}}]}""");

    private static ServerFrame Resolved() => FrameParser.Parse("""{"type":"question-resolved","requestId":"q1"}""");

    [Fact]
    public void AQuestionIsReadFromTheStream()
    {
        var request = Asked();
        Assert.Equal(["DB", "Lang"], request.QuestionList.Select(question => question.Header));
        Assert.Equal("one file", request.QuestionList[0].OptionList[0].Description);
        Assert.False(request.QuestionList[0].MultiSelect);
        Assert.True(request.QuestionList[1].MultiSelect);
    }

    [Fact]
    public void TheCommandLineOfAQuestionReadsAsTheQuestions()
    {
        using var input = JsonDocument.Parse("""{"questions":[{"question":"Which database?"},{"question":"Which languages?"}]}""");
        Assert.Equal("ask_user  Which database? · Which languages?", CodeTimeline.CommandOf("ask_user", input.RootElement));
    }

    [Fact]
    public void OneChoiceReplacesTheOtherAndTypedWordsWhereOnlyOneMayBeGiven()
    {
        var draft = new QuestionDraft(Asked());
        draft.Pick(0, "SQLite", true);
        draft.Pick(0, "Postgres", true);
        Assert.False(draft.IsPicked(0, "SQLite"));
        draft.Type(0, "DuckDB");
        Assert.False(draft.IsPicked(0, "Postgres"));
        draft.Pick(0, "SQLite", true);
        Assert.Equal("", draft.Other(0));
    }

    [Fact]
    public void SendWaitsForEveryQuestionAndKeepsTheOfferedOrder()
    {
        var draft = new QuestionDraft(Asked());
        draft.Pick(0, "SQLite", true);
        Assert.False(draft.CanSubmit);
        draft.Type(1, "   ");
        Assert.False(draft.CanSubmit);
        draft.Pick(1, "English", true);
        draft.Pick(1, "Thai", true);
        draft.Type(1, " Japanese ");
        Assert.True(draft.CanSubmit);

        var sent = JsonDocument.Parse(ClientFrames.QuestionResponse("q1", draft.Answers())).RootElement;
        Assert.Equal("question-response", sent.GetProperty("type").GetString());
        var answers = sent.GetProperty("answers");
        Assert.Equal("""{"picked":["SQLite"]}""", answers[0].GetRawText());
        Assert.Equal("""{"picked":["Thai","English"],"other":"Japanese"}""", answers[1].GetRawText());

        draft.Sent = true;
        Assert.False(draft.CanSubmit);
    }

    [Fact]
    public void ClosingTheCardSendsNoAnswers()
    {
        var sent = JsonDocument.Parse(ClientFrames.QuestionResponse("q1", null)).RootElement;
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("answers").ValueKind);
    }

    [Fact]
    public void BothSendsSayTheCardCanBeShown()
    {
        Assert.Contains("\"canAsk\":true", ClientFrames.ChatSend(1, "hi", [], null));
        Assert.Contains("\"canAsk\":true", ClientFrames.CodeSend(1, "hi"));
    }

    [Fact]
    public void ACodeSessionShowsItsOwnQuestionUntilItIsResolved()
    {
        var live = new CodeTimeline(5).Reduce(FrameParser.Parse(
            EventFrame));
        Assert.Equal("q1", Assert.Single(live.QuestionList).Id);
        Assert.Empty(live.Reduce(Resolved()).QuestionList);

        Assert.Single(new CodeTimeline(5).Reduce(Welcome()).QuestionList);
        Assert.Empty(new CodeTimeline(6).Reduce(Welcome()).QuestionList);

        // Back on the session after looking at another: the history brings the question with it.
        var reopened = new CodeTimeline(5).Reduce(FrameParser.Parse(
            $$"""{"type":"code-history","id":5,"session":{"id":5,"running":true},"messages":[],"hasMore":false,"pendingQuestions":[{{Request}}]}"""));
        Assert.Single(reopened.QuestionList);
    }

    [Fact]
    public void AChatShowsOnlyItsOwnQuestion()
    {
        var chat = new ChatTimeline(3).Reduce(Welcome());
        Assert.Single(chat.QuestionList);
        Assert.Empty(chat.Reduce(Resolved()).QuestionList);
        Assert.Empty(new ChatTimeline(4).Reduce(Welcome()).QuestionList);
    }

    [Fact]
    public void AfterAReconnectASentCardThatIsStillOpenCanBeSentAgain()
    {
        var drafts = new QuestionDrafts();
        var draft = drafts.For(Asked());
        draft.Pick(0, "SQLite", true);
        draft.Type(1, "Japanese");
        draft.Tab = 1;
        draft.Sent = true;

        drafts.Reconnected();

        var again = drafts.For(Asked());
        Assert.NotSame(draft, again);
        Assert.True(again.CanSubmit);
        Assert.True(again.IsPicked(0, "SQLite"));
        Assert.Equal("Japanese", again.Other(1));
        Assert.Equal(1, again.Tab);
        // One that was never sent stays as it is (the box keeps its caret).
        drafts.Reconnected();
        Assert.Same(again, drafts.For(Asked()));
    }

    [Fact]
    public void ACodeSessionGetsItsPermissionCardBackAndNoOtherSessions()
    {
        const string asked = """{"id":"p1","tool":"write_file","codeId":5}""";
        var welcome = FrameParser.Parse($$"""{"type":"welcome","agents":[],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[{{asked}}]}""");
        Assert.Equal("p1", Assert.Single(new CodeTimeline(5).Reduce(welcome).PermissionList).Id);
        Assert.Empty(new CodeTimeline(6).Reduce(welcome).PermissionList);

        string History(string extra) => $$"""{"type":"code-history","id":5,"session":{"id":5,"running":true},"messages":[],"hasMore":false{{extra}}}""";
        var reopened = new CodeTimeline(5).Reduce(FrameParser.Parse(History($$""","pendingPermissions":[{{asked}}]""")));
        Assert.Equal("p1", Assert.Single(reopened.PermissionList).Id);
        // A core that does not send the list leaves the card alone; one that sends an empty list takes it away.
        Assert.Single(reopened.Reduce(FrameParser.Parse(History(""))).PermissionList);
        Assert.Empty(reopened.Reduce(FrameParser.Parse(History(""","pendingPermissions":[]"""))).PermissionList);
    }

    [Fact]
    public void TheDraftOfAnOpenQuestionStaysTheSameOne()
    {
        var drafts = new QuestionDrafts();
        var first = drafts.For(Asked());
        Assert.Same(first, drafts.For(Asked()));
        drafts.Forget("q1");
        Assert.NotSame(first, drafts.For(Asked()));
    }
}
