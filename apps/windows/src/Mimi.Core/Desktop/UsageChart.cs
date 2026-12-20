using Mimi.Core.Protocol;

namespace Mimi.Core.Desktop;

/// <summary>One point of the usage graph: the step (1-based model call) and its value in tokens.</summary>
public sealed record UsagePoint(int Step, double Value);

/// <summary>A point on the graph, in pixels.</summary>
public readonly record struct ChartPoint(double X, double Y);

/// <summary>A label's box on the graph, in pixels: its top-left corner and its measured size.</summary>
public readonly record struct ChartBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Holds(ChartPoint point) => point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Bottom;
}

/// <summary>The plot's drawing area, in pixels.</summary>
public readonly record struct ChartBounds(double Left, double Top, double Right, double Bottom);

/// <summary>
/// What the Usage tab's graph draws from a session's steps: the context of every call, the running
/// total, and a forecast of the next steps (a straight line through the newest context points).
/// Pure math, so the drawing stays in the window and this is tested without one.
/// </summary>
public sealed class UsageChart
{
    /// <summary>How many of the newest context points the forecast line is fitted to.</summary>
    public const int ForecastFit = 6;

    /// <summary>The least room between two labels that share a column, in pixels.</summary>
    public const double LabelGap = 2;

    public IReadOnlyList<UsagePoint> Context { get; }
    public IReadOnlyList<UsagePoint> Total { get; }
    /// <summary>The next steps, starting at the last context point so the dashed line joins the solid one.</summary>
    public IReadOnlyList<UsagePoint> Forecast { get; }
    /// <summary>The largest value any drawn line has (at least 1), for the y scale.</summary>
    public double Max { get; }

    private UsageChart(IReadOnlyList<UsagePoint> context, IReadOnlyList<UsagePoint> total, IReadOnlyList<UsagePoint> forecast)
    {
        Context = context;
        Total = total;
        Forecast = forecast;
        // The total is only a stat: it dwarfs the context and would flatten the graph.
        Max = Math.Max(1, context.Concat(forecast).Select(point => point.Value).DefaultIfEmpty(0).Max());
    }

    public bool Empty => Context.Count == 0;

    /// <summary>Builds the lines of a session's steps; <paramref name="forecastSteps"/> extra steps are projected.
    /// Calls that recorded no tokens at all are left out: a 0 point would drag the context line to the floor
    /// and say nothing (a provider that reports no usage).</summary>
    public static UsageChart Of(IReadOnlyList<CodeUsageStepView> steps, int forecastSteps = 3)
    {
        var context = new List<UsagePoint>();
        var total = new List<UsagePoint>();
        long running = 0;
        foreach (var step in steps.Where(step => step.ContextTokens > 0 || step.OutputTokens > 0))
        {
            context.Add(new UsagePoint(context.Count + 1, step.ContextTokens));
            running += step.ContextTokens + step.OutputTokens;
            total.Add(new UsagePoint(total.Count + 1, running));
        }
        return new UsageChart(context, total, ForecastOf(context, ForecastFit, forecastSteps));
    }

    /// <summary>
    /// A straight line through the last <paramref name="fit"/> points (least squares), continued for
    /// <paramref name="beyond"/> steps after the last one. Fewer than two points cannot lean, so no line.
    /// </summary>
    public static IReadOnlyList<UsagePoint> ForecastOf(IReadOnlyList<UsagePoint> points, int fit, int beyond)
    {
        if (points.Count < 2 || beyond <= 0) return [];
        var used = points.Skip(Math.Max(0, points.Count - Math.Max(2, fit))).ToList();
        var meanX = used.Average(point => (double)point.Step);
        var meanY = used.Average(point => point.Value);
        var sxx = used.Sum(point => (point.Step - meanX) * (point.Step - meanX));
        var sxy = used.Sum(point => (point.Step - meanX) * (point.Value - meanY));
        var slope = sxx == 0 ? 0 : sxy / sxx;
        var line = new List<UsagePoint> { points[^1] };
        for (var step = points[^1].Step + 1; step <= points[^1].Step + beyond; step++)
            line.Add(new UsagePoint(step, Math.Max(0, meanY + slope * (step - meanX))));
        return line;
    }

    /// <summary>Keeps one label inside the plot (a graph with a single end label).</summary>
    public static ChartBox PlaceLabel(ChartBox label, ChartBounds plot) => Inside(label, plot);

    /// <summary>
    /// Where the graph's two end labels go. Both are kept inside the plot. When their boxes share a
    /// column and are closer than <see cref="LabelGap"/> vertically, the higher one moves up; when there
    /// is no room above, the lower one goes under its dot. A label is not left over the other dot's
    /// centre when another place inside the plot is free. Labels that do not collide keep their place.
    /// The boxes carry the labels' measured sizes, so nothing here guesses them.
    /// </summary>
    public static (ChartBox First, ChartBox Second) PlaceEndLabels(
        ChartBox first, ChartPoint firstDot, ChartBox second, ChartPoint secondDot, ChartBounds plot)
    {
        var a = Inside(first, plot);
        var b = Inside(second, plot);
        if (SharesColumn(a, b))
        {
            // The higher label is the upper one; on a tie the one over the higher dot (then the first).
            var aAbove = a.Y != b.Y ? a.Y < b.Y : firstDot.Y <= secondDot.Y;
            var upper = aAbove ? a : b;
            var lower = aAbove ? b : a;
            if (lower.Y - upper.Bottom < LabelGap)
            {
                var up = lower.Y - LabelGap - upper.Height;
                if (up >= plot.Top)
                {
                    upper = upper with { Y = up };
                }
                else
                {
                    // No room above: the lower label goes under its dot, as far as the plot allows.
                    var dot = aAbove ? secondDot : firstDot;
                    var down = Math.Min(Math.Max(dot.Y + LabelGap, upper.Bottom + LabelGap), plot.Bottom - lower.Height);
                    lower = lower with { Y = down };
                    // The bottom may have no room either: the upper one takes what is left at the top.
                    if (lower.Y - upper.Bottom < LabelGap) upper = upper with { Y = Math.Max(plot.Top, lower.Y - LabelGap - upper.Height) };
                }
                if (aAbove) { a = upper; b = lower; }
                else { b = upper; a = lower; }
            }
        }
        a = Clear(a, b, secondDot, firstDot, plot);
        b = Clear(b, a, firstDot, secondDot, plot);
        return (a, b);
    }

    private static ChartBox Inside(ChartBox box, ChartBounds plot)
    {
        var x = Math.Max(plot.Left, Math.Min(box.X, plot.Right - box.Width));
        var y = Math.Max(plot.Top, Math.Min(box.Y, plot.Bottom - box.Height));
        return box with { X = x, Y = y };
    }

    private static bool SharesColumn(ChartBox a, ChartBox b) => a.X < b.Right && b.X < a.Right;

    private static bool Apart(ChartBox a, ChartBox b) =>
        !SharesColumn(a, b) || a.Bottom + LabelGap <= b.Y || b.Bottom + LabelGap <= a.Y;

    /// <summary>A label over the other dot's centre moves to a free side of its own dot, when one is inside and clear.</summary>
    private static ChartBox Clear(ChartBox label, ChartBox other, ChartPoint otherDot, ChartPoint ownDot, ChartBounds plot)
    {
        if (!label.Holds(otherDot)) return label;
        var above = label with { Y = ownDot.Y - LabelGap - label.Height };
        var below = label with { Y = ownDot.Y + LabelGap };
        var tries = label.Y + label.Height / 2 <= ownDot.Y ? new[] { above, below } : new[] { below, above };
        foreach (var moved in tries)
        {
            if (moved.Y < plot.Top || moved.Bottom > plot.Bottom) continue;
            if (moved.Holds(otherDot) || !Apart(moved, other)) continue;
            return moved;
        }
        return label;
    }
}
