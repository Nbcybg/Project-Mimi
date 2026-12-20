using System.Text.Json;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;

namespace Mimi.Core.Tests;

/// <summary>The Usage tab's graph math: the context line, the running total and the forecast.</summary>
public class UsageChartTests
{
    [Fact]
    public void The_context_is_each_call_and_the_total_runs_up()
    {
        var chart = UsageChart.Of([
            new CodeUsageStepView("a", ContextTokens: 100, OutputTokens: 20),
            new CodeUsageStepView("b", ContextTokens: 180, OutputTokens: 30),
            new CodeUsageStepView("c", ContextTokens: 240, OutputTokens: 10),
        ]);
        Assert.Equal([100d, 180d, 240d], chart.Context.Select(point => point.Value));
        Assert.Equal([120d, 330d, 580d], chart.Total.Select(point => point.Value));
        Assert.Equal(453.33, chart.Max, 2); // the forecast's last point, not the total
        Assert.False(chart.Empty);
    }

    [Fact]
    public void A_step_that_recorded_no_tokens_is_not_drawn()
    {
        var chart = UsageChart.Of([
            new CodeUsageStepView("a", ContextTokens: 100, OutputTokens: 20),
            new CodeUsageStepView("b"), // a provider that reported nothing: not a 0 context
            new CodeUsageStepView("c", ContextTokens: 140, OutputTokens: 10),
        ]);
        Assert.Equal([100d, 140d], chart.Context.Select(point => point.Value));
    }

    [Fact]
    public void The_forecast_leans_on_the_newest_points_and_joins_the_last_one()
    {
        var points = new[] { 100, 120, 140, 160, 180 }.Select((value, i) => new UsagePoint(i + 1, value)).ToList();
        var forecast = UsageChart.ForecastOf(points, fit: 6, beyond: 3);
        Assert.Equal(5, forecast[0].Step); // starts on the last real point, so the dashed line touches the solid one
        Assert.Equal(180, forecast[0].Value);
        Assert.Equal([200d, 220d, 240d], forecast.Skip(1).Select(point => point.Value));
    }

    [Fact]
    public void A_falling_forecast_stops_at_zero_and_one_point_cannot_lean()
    {
        var falling = new[] { 500, 400, 300, 200, 100 }.Select((value, i) => new UsagePoint(i + 1, value)).ToList();
        Assert.All(UsageChart.ForecastOf(falling, fit: 6, beyond: 4).Skip(1), point => Assert.Equal(0, point.Value));
        Assert.Empty(UsageChart.ForecastOf([new UsagePoint(1, 100)], fit: 6, beyond: 3));
        Assert.True(UsageChart.Of([]).Empty);
        Assert.Equal(1, UsageChart.Of([]).Max);
    }
}

/// <summary>Where the graph's two end labels go: inside the plot and never on each other.</summary>
public class UsageLabelTests
{
    private static readonly ChartBounds Plot = new(0, 0, 300, 160);
    private static ChartBox Box(double x, double y, double width = 30, double height = 13) => new(x, y, width, height);
    private static ChartPoint Dot(double x, double y) => new(x, y);

    [Fact]
    public void Close_values_push_the_higher_label_up()
    {
        var (now, end) = UsageChart.PlaceEndLabels(Box(100, 80), Dot(110, 98), Box(120, 88), Dot(140, 106), Plot);
        Assert.Equal(88 - UsageChart.LabelGap - 13, now.Y); // 73: just above the other, not on it
        Assert.Equal(88, end.Y); // the lower one stays over its dot
        Assert.Equal((100d, 120d), (now.X, end.X));
    }

    [Fact]
    public void Equal_values_leave_two_pixels_between_the_labels()
    {
        var (first, second) = UsageChart.PlaceEndLabels(Box(100, 80), Dot(110, 98), Box(120, 80), Dot(140, 98), Plot);
        Assert.Equal(80 - UsageChart.LabelGap - 13, first.Y);
        Assert.Equal(80, second.Y);
        Assert.True(first.Bottom + UsageChart.LabelGap <= second.Y);
    }

    [Fact]
    public void A_falling_forecast_moves_the_current_label_up()
    {
        var (now, end) = UsageChart.PlaceEndLabels(Box(100, 72), Dot(110, 90), Box(120, 80), Dot(200, 110), Plot);
        Assert.Equal(80 - UsageChart.LabelGap - 13, now.Y);
        Assert.Equal(80, end.Y);
    }

    [Fact]
    public void At_the_top_the_lower_label_goes_under_its_dot()
    {
        // No room above either label: the one over the lower dot goes below it, clear of the other.
        var (now, end) = UsageChart.PlaceEndLabels(Box(100, 0), Dot(110, 5), Box(120, 0), Dot(140, 8), Plot);
        Assert.Equal(0, now.Y);
        Assert.Equal(15, end.Y); // 2 under the label above (13 tall)
        Assert.True(end.Y >= 8);
    }

    [Fact]
    public void At_the_bottom_the_higher_label_still_moves_up()
    {
        var (now, end) = UsageChart.PlaceEndLabels(Box(100, 140), Dot(110, 158), Box(120, 146), Dot(130, 160), Plot);
        Assert.Equal(146 - UsageChart.LabelGap - 13, now.Y);
        Assert.Equal(146, end.Y);
        Assert.True(end.Bottom <= Plot.Bottom);
    }

    [Fact]
    public void Far_apart_values_are_left_alone()
    {
        var first = Box(10, 20);
        var second = Box(200, 120);
        var (a, b) = UsageChart.PlaceEndLabels(first, Dot(20, 38), second, Dot(210, 138), Plot);
        Assert.Equal(first, a);
        Assert.Equal(second, b);
    }

    [Fact]
    public void Labels_are_kept_inside_the_plot()
    {
        var (a, b) = UsageChart.PlaceEndLabels(Box(-20, -5), Dot(0, 10), Box(290, 155), Dot(300, 170), Plot);
        Assert.Equal(Box(0, 0), a);
        Assert.Equal(Box(270, 147), b);
    }

    [Fact]
    public void A_label_over_the_other_dot_moves_to_a_free_side_of_its_own()
    {
        // The first label (100..150, 30..43) sits on the second dot (140, 40); above its own dot
        // is still on it, below is free.
        var (now, end) = UsageChart.PlaceEndLabels(Box(100, 30, 50), Dot(110, 50), Box(120, 100), Dot(140, 40), Plot);
        Assert.Equal(52, now.Y); // 2 under its own dot
        Assert.Equal(100, end.Y);
    }
}

/// <summary>The turn card's counts and clock.</summary>
public class TurnStatsTests
{
    [Fact]
    public void Edits_and_errors_come_from_the_newest_turn()
    {
        var usage = new CodeUsageView(
            Tokens: 900,
            CostUsd: 0.12,
            Turn: new CodeTurnView("2026-12-20T10:00:00Z", Tokens: 900, Edits: 3, Errors: 1, CostUsd: 0.12));
        var stats = CodeTurnStats.ForTurn(usage, "2026-12-20T10:00:00Z");
        Assert.NotNull(stats);
        Assert.Equal((3, 1, 900L), (stats!.Edits, stats.Errors, stats.Tokens));
        Assert.Equal(0.12, stats.CostUsd);
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(83, "01:23")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3864, "1:04:24")]
    public void The_clock_reads_seconds_minutes_and_hours(int seconds, string text) =>
        Assert.Equal(text, TurnClock.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_negative_span_is_zero() => Assert.Equal("00:00", TurnClock.Format(TimeSpan.FromSeconds(-5)));
}

/// <summary>How a cost is written when some calls have no known price.</summary>
public class CostTextTests : IDisposable
{
    public void Dispose() => Loc.Set(Loc.DefaultLanguage);

    [Fact]
    public void A_priced_cost_is_the_amount()
    {
        Assert.Equal("US$0.12", CostText.Format(0.12, 0));
        Assert.Equal("US$0.00", CostText.Format(0, 0));
        Assert.Equal("US$1.2345", CostText.Format(1.2345, 0));
        Assert.Equal(CostKind.Known, CostText.Kind(0.12, 0));
    }

    [Fact]
    public void Some_unpriced_calls_make_the_amount_a_floor()
    {
        Assert.Equal("US$0.12+", CostText.Format(0.12, 2));
        Assert.Equal(CostKind.Partial, CostText.Kind(0.12, 2));
    }

    [Fact]
    public void No_price_at_all_says_so_in_the_language()
    {
        Loc.Set("en");
        Assert.Equal("price unknown", CostText.Format(0, 3));
        Loc.Set("th");
        Assert.Equal("ไม่ทราบราคา", CostText.Format(0, 3));
        Assert.Equal(CostKind.Unknown, CostText.Kind(0, 3));
    }

    [Fact]
    public void A_turn_with_nothing_priced_yet_has_no_price()
    {
        Loc.Set("en");
        Assert.Equal("–", CostText.Turn(0, 0, 0)); // no call logged yet
        Assert.Equal("US$0.00", CostText.Turn(900, 0, 0)); // a free model still has a price
        Assert.Equal("price unknown", CostText.Turn(0, 0, 2));
        Assert.Equal("US$0.12+", CostText.Turn(900, 0.12, 2)); // some calls unpriced
    }
}

/// <summary>The turn card: only the newest turn's own numbers, never the session's.</summary>
public class TurnCardTests
{
    private static readonly CodeUsageView Usage = new(
        Tokens: 5000,
        CostUsd: 1.5,
        Turn: new CodeTurnView("2026-12-20T10:00:00Z", Tokens: 900, Edits: 2, Errors: 1, CostUsd: 0.12, UnknownCalls: 1));

    [Fact]
    public void The_turn_card_has_the_turns_edits_errors_and_cost()
    {
        var stats = CodeTurnStats.ForTurn(Usage, "2026-12-20T10:00:00.000+00:00");
        Assert.NotNull(stats);
        Assert.Equal((2, 1, 900L, 0.12, 1), (stats!.Edits, stats.Errors, stats.Tokens, stats.CostUsd, stats.UnknownCalls));
    }

    [Fact]
    public void Another_turns_frame_and_an_older_core_show_nothing()
    {
        Assert.Null(CodeTurnStats.ForTurn(Usage, "2026-12-20T11:00:00Z")); // the usage is of an older turn
        Assert.Null(CodeTurnStats.ForTurn(Usage, null)); // no message yet
        Assert.Null(CodeTurnStats.ForTurn(new CodeUsageView(Tokens: 5000, CostUsd: 1.5), "2026-12-20T10:00:00Z")); // older core
    }

    [Fact]
    public void The_newest_user_message_includes_what_was_just_sent()
    {
        var timeline = new CodeTimeline(1,
            Messages:
            [
                new ChatMessageView(1, "user", CreatedAt: "2026-12-20T10:00:00Z"),
                new ChatMessageView(2, "assistant", CreatedAt: "2026-12-20T10:00:05Z"),
            ],
            Pending: [new PendingMessage("c", "new words", [], CreatedAt: "2026-12-20T10:01:00Z")]);
        Assert.Equal("2026-12-20T10:01:00Z", CodeTurnStats.NewestUserAt(timeline));
        Assert.Equal("2026-12-20T10:00:00Z", CodeTurnStats.NewestUserAt(timeline with { Pending = [] }));
        Assert.Null(CodeTurnStats.NewestUserAt(null));
        Assert.Null(CodeTurnStats.NewestUserAt(new CodeTimeline(1)));
    }

    [Fact]
    public void The_new_usage_fields_are_optional_on_the_wire()
    {
        using var old = JsonDocument.Parse("""{"tokens":10,"costUsd":0.5}""");
        var none = MimiJson.Decode<CodeUsageView>(old.RootElement)!;
        Assert.Null(none.UnknownCalls);
        Assert.Null(none.TreeCostUsd);
        Assert.Null(none.TreeUnknownCalls);
        Assert.Null(none.Turn);

        using var fresh = JsonDocument.Parse("""
            {"tokens":10,"costUsd":0.5,"unknownCalls":2,"treeCostUsd":1.2,"treeUnknownCalls":1,
             "turn":{"startedAt":"2026-12-20T10:00:00Z","tokens":5,"edits":1,"errors":0,"costUsd":0.1,"unknownCalls":1}}
            """);
        var usage = MimiJson.Decode<CodeUsageView>(fresh.RootElement)!;
        Assert.Equal(2, usage.UnknownCalls);
        Assert.Equal(1.2, usage.TreeCostUsd);
        Assert.Equal(1, usage.TreeUnknownCalls);
        Assert.Equal("2026-12-20T10:00:00Z", usage.Turn!.StartedAt);
        Assert.Equal((5L, 1, 0, 0.1, 1), (usage.Turn.Tokens, usage.Turn.Edits, usage.Turn.Errors, usage.Turn.CostUsd, usage.Turn.UnknownCalls));
    }
}
