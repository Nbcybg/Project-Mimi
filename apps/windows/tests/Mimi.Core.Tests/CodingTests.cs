using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

public class CodingTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void A_report_card_names_the_session_to_open_and_needs_an_id()
    {
        var data = Cards.Report(new CardView("code_report", "Code session #7", Json("""{"codeId":7,"title":"Animatic","folder":"/work/animatic","status":"waiting"}""")))!;
        Assert.Equal(new CodeReportCardData(7, "Animatic", "/work/animatic", "waiting"), data);
        Assert.True(Cards.Knows("code_report"));
        Assert.Null(Cards.Report(new CardView("code_report", "x", Json("""{"title":"no id"}"""))));
        Assert.Null(Cards.Report(new CardView("code_report", "x", Json("""{"codeId":"7"}"""))));
    }

    [Fact]
    public void A_core_without_coding_settings_shows_none()
    {
        Assert.Null(CodingSettings.From(Json("{}")));
        Assert.Null(CodingSettings.From(default));
    }

    [Fact]
    public void Coding_settings_are_read_and_sent_back_without_empty_rows_or_bypass()
    {
        var read = CodingSettings.From(Json("""{"coding":{"chat":false,"maxMode":"manual","models":[{"model":"lab/coder","effort":"high","note":"writes code"},{"model":""}]}}"""))!;
        Assert.False(read.Chat);
        Assert.Equal("manual", read.MaxMode);
        Assert.Equal([new FavouriteModel("lab/coder", "high", "writes code")], read.Models);

        var change = (read with { MaxMode = "bypass", Models = [.. read.Models, new FavouriteModel("", "", "typed but no model")] }).ToChange();
        Assert.Equal("""{"chat":false,"maxMode":"build","models":[{"model":"lab/coder","effort":"high","note":"writes code"}]}""", change.ToJsonString());
    }

    [Fact]
    public void The_list_of_jobs_is_read_and_only_a_budget_stop_asks_for_more()
    {
        var frame = Assert.IsType<ServerFrame.CodeJobs>(FrameParser.Parse("""{"type":"code-jobs","jobs":[{"id":"job-1","title":"Animatic","state":"paused","reason":"budget","round":2,"tokens":90,"maxTokens":200000,"maxUsd":3,"codeId":4},{"id":"job-2","state":"done"}]}"""));
        Assert.Equal((100000L, 1.5), frame.List[0].More);
        Assert.True(frame.List[0].IsOpen);
        Assert.False(frame.List[1].IsOpen);
        Assert.Equal((0L, 0d), (frame.List[0] with { Reason = "same-error" }).More);
    }

    [Fact]
    public void A_coding_tool_question_does_not_repeat_its_raw_input()
    {
        var request = new PermissionRequest("1", "code_start_session", Summary: "เริ่มงาน", Input: Json("""{"task":"x"}"""));
        Assert.Equal("", PermissionItem.DetailOf(request));
    }
}
