using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The dock's Usage tab, as foldable cards: what the open session spent (share of the window, tokens
/// against the compact size, cache), the context graph per step with a forecast, the zones the context
/// is made of, the breakdown by part (session vs setup) and the turn now. Numbers come from the
/// code-activity frame's usage; <see cref="UsageChart"/> and <see cref="CodeTurnStats"/> do the math.
/// </summary>
internal sealed partial class Workspace
{
    private readonly StackPanel usageRows = new() { Spacing = 10, Padding = new Thickness(16, 12, 16, 16) };
    private readonly StackPanel usageStats = new() { Spacing = 10 };
    private readonly Canvas usagePlot = new() { Height = 190 };
    private readonly Grid usagePlotHost = new();
    private readonly Grid zoneBar = new() { Height = 12 };
    private readonly StackPanel zoneRows = new() { Spacing = 6 };
    private readonly StackPanel breakdownRows = new() { Spacing = 4 };
    private readonly StackPanel turnRows = new() { Spacing = 8 };
    private TextBlock? turnClock;
    private Microsoft.UI.Xaml.DispatcherTimer? turnTimer;
    private DateTimeOffset? clockStarted;
    private int turnTicks;
    private Expander? usageCard, chartCard, zoneCard, breakdownCard, turnCard;
    private CodeUsageView usageShown = new();
    /// <summary>The parts the person unfolded, kept over a repaint (as <c>openBlocks</c> keeps the chat's); cleared for another session.</summary>
    private readonly HashSet<string> openUsageParts = new(StringComparer.Ordinal);
    private long usagePartsFor;
    /// <summary>The context share the bar showed last time, for its fill and its percent text to move from.</summary>
    private double usageMeterShown;
    /// <summary>The zone shares of the last draw, by zone key, for the segments to widen or shrink from.</summary>
    private Dictionary<string, double> usageZonesShown = [];
    /// <summary>The percent each part showed last time, by slot ("zone:file", "part:tools"), for its text to count from.</summary>
    private Dictionary<string, double> usagePercentShown = [];

    /// <summary>The Usage tab is the chosen one and its panel is really on screen.</summary>
    private bool UsageOnScreen => layout.DockTab == DockTabs.Usage && rightZoneShown;

    /// <summary>A turn is running (the session says so, or the conversation is still streaming it).</summary>
    private bool TurnRunning => OpenSessionView?.Running == true || code?.Timeline is { Busy: true };

    private Border UsagePane()
    {
        var refresh = Ui.IconButton(Ui.GlyphRefresh, () => { code?.RefreshActivity(); if (rawShown) code?.AskRawContext(); }, Loc.T("workspace.usage_refresh"), id: "WorkspaceUsageRefresh", size: 32);
        usageCard = UsageCard(Loc.T("workspace.usage_session"), usageStats, "WorkspaceUsageCard");

        usagePlotHost.Children.Add(usagePlot);
        usagePlotHost.SizeChanged += (_, _) => DrawUsageChart();
        var chartBody = new StackPanel { Spacing = 8 };
        chartBody.Children.Add(Ui.Row(16,
            LegendItem(Loc.T("workspace.usage_line_context"), "Accent"),
            LegendItem(Loc.T("workspace.usage_line_forecast"), "Violet", dashed: true)));
        chartBody.Children.Add(usagePlotHost);
        chartCard = UsageCard(Loc.T("workspace.usage_graph"), chartBody, "WorkspaceUsageGraphCard");

        var zoneBody = new StackPanel { Spacing = 10 };
        zoneBody.Children.Add(zoneBar);
        zoneBody.Children.Add(zoneRows);
        zoneCard = UsageCard(Loc.T("workspace.usage_zones"), zoneBody, "WorkspaceUsageZonesCard");

        breakdownCard = UsageCard(Loc.T("workspace.usage_breakdown"), breakdownRows, "WorkspaceUsageBreakdownCard");
        turnCard = UsageCard(Loc.T("workspace.usage_turn"), turnRows, "WorkspaceUsageTurnCard");
        foreach (var card in new[] { usageCard, chartCard, zoneCard, breakdownCard, turnCard }) usageRows.Children.Add(card);
        rawOpen = Ui.Button(Loc.T("workspace.raw_open"), OpenRawContext, id: "WorkspaceRawOpen", tip: Loc.T("workspace.raw_open_tip"));
        rawOpen.HorizontalAlignment = HorizontalAlignment.Stretch;
        usageRows.Children.Insert(1, rawOpen);

        var scroll = new ScrollViewer { Content = usageRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(scroll, "WorkspaceUsageScroll");
        usageScroll = scroll;
        var pane = Pane(TabLabel(DockTabs.Usage).ToUpperInvariant(), Ui.Row(4, refresh), scroll, "WorkspaceUsagePane");
        PaintUsagePane();
        return pane;
    }

    /// <summary>A card whose body folds away: the state stays because the card is made once and only its body is repainted.</summary>
    private static Expander UsageCard(string title, UIElement body, string id)
    {
        var card = new Expander
        {
            Header = title,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = body,
        };
        AutomationProperties.SetAutomationId(card, id);
        Motion.Accordion(card);
        return card;
    }

    private void PaintUsagePane()
    {
        if (usageCard is null || chartCard is null || zoneCard is null || breakdownCard is null || turnCard is null) return; // before the dock is built
        if (!UsageOnScreen) return; // painted when the tab becomes visible
        var session = OpenSessionView;
        if ((session?.Id ?? 0) != usagePartsFor)
        {
            // Another session opened: what was unfolded (and what the meters showed) in the last one means nothing here.
            usagePartsFor = session?.Id ?? 0;
            CloseRawContext();
            openUsageParts.Clear();
            usageMeterShown = 0;
            usageZonesShown.Clear();
            usagePercentShown.Clear();
        }
        if (rawOpen is not null) rawOpen.Visibility = session is null || code is null ? Visibility.Collapsed : Visibility.Visible;
        if (rawShown)
        {
            PaintRawContext();
            return;
        }
        foreach (var body in new[] { usageStats, zoneRows, breakdownRows, turnRows }) body.Children.Clear();
        zoneBar.Children.Clear();
        zoneBar.ColumnDefinitions.Clear();
        if (session is null || code is null)
        {
            usageShown = new CodeUsageView();
            usageStats.Children.Add(Ui.Hint(Loc.T("workspace.tab_needs_session"), "Faint"));
            foreach (var card in new[] { chartCard, zoneCard, breakdownCard, turnCard }) card.Visibility = Visibility.Collapsed;
            StopTurnClock();
            DrawUsageChart();
            return;
        }
        foreach (var card in new[] { chartCard, zoneCard, breakdownCard, turnCard }) card.Visibility = Visibility.Visible;
        usageShown = code.Timeline is null ? new CodeUsageView() : code.Usage;
        PaintUsageStats();
        PaintZones();
        PaintBreakdown();
        PaintTurn();
        FollowTurnClock(); // the card was just painted: only the timer has to start or stop
        DrawUsageChart();
    }

    private void PaintUsageStats()
    {
        var window = usageShown.WindowTokens;
        var share = window > 0 ? Math.Round(100.0 * usageShown.ContextTokens / window) : (double?)null;
        var cache = usageShown.InputTokens > 0 ? Math.Round(100.0 * usageShown.CachedTokens / usageShown.InputTokens) : (double?)null;
        var compact = usageShown.CompactAtTokens > 0 ? Tokens(usageShown.CompactAtTokens) : Loc.T("workspace.usage_compact_auto");
        var meterFrom = usageMeterShown;
        Action<TextBlock>? countShare = null;
        if (share is { } counted) countShare = text => Motion.CountText(text, meterFrom, counted, value => $"{Math.Round(value):0}%");
        usageStats.Children.Add(Ui.Row(32,
            UsageStat(Loc.T("workspace.usage_pct"), share is { } p ? $"{p:0}%" : "–", "WorkspaceUsagePct", countShare),
            UsageStat(Loc.T("workspace.usage_tokens_label"), Tokens(usageShown.Tokens), "WorkspaceUsageTokens"),
            UsageStat(Loc.T("workspace.usage_cache"), cache is { } c ? $"{c:0}%" : "–", "WorkspaceUsageCache")));
        if (share is { } filled)
        {
            usageStats.Children.Add(UsageMeter(filled, meterFrom));
            usageMeterShown = filled;
        }
        usageStats.Children.Add(new TextBlock
        {
            Text = Loc.T("workspace.usage_against", ("used", Tokens(usageShown.ContextTokens)), ("compact", compact)),
            FontSize = 12,
            Foreground = Theme.Brush("Muted"),
            TextWrapping = TextWrapping.Wrap,
        });
        var treeTokens = Tokens(usageShown.TreeTokens);
        usageStats.Children.Add(Ui.Hint(usageShown.Tokens == 0
            ? Loc.T("workspace.usage_none_yet")
            : usageShown.TreeCostUsd is { } treeCost
                ? Loc.T("workspace.usage_tree", ("tokens", treeTokens), ("cost", CostText.Format(treeCost, usageShown.TreeUnknownCalls ?? 0)))
                : Loc.T("workspace.usage_tree_tokens", ("tokens", treeTokens)), "Faint"));
    }

    /// <summary>
    /// The context share as a bar: the track spans the width, the fill takes the share's column, and the
    /// fill springs from the share drawn last time (from nothing the first time).
    /// </summary>
    private static FrameworkElement UsageMeter(double share, double from)
    {
        var to = Math.Min(100, share);
        var track = new Grid { Height = 4 };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(to, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - to, GridUnitType.Star) });
        var ground = new Border { Background = Theme.Brush("Line"), CornerRadius = new CornerRadius(2) };
        Grid.SetColumnSpan(ground, 2);
        track.Children.Add(ground);
        var fill = new Border { Background = Theme.Brush("Accent"), CornerRadius = new CornerRadius(2) };
        track.Children.Add(fill);
        Motion.Meter(fill, Math.Min(100, from), to);
        return track;
    }

    // ---------- the zones the context is made of ----------

    private void PaintZones()
    {
        var zones = usageShown.Context?.ZoneList.Where(zone => zone.Tokens > 0).ToList() ?? [];
        var total = zones.Sum(zone => zone.Tokens);
        if (zones.Count == 0)
        {
            zoneRows.Children.Add(Ui.Hint(Loc.T("workspace.usage_context_none"), "Faint"));
            return;
        }
        foreach (var zone in zones)
        {
            // The width is the share the bar draws (never a sliver): the segment springs there from what it drew last time.
            var share = Math.Max(0.02, (double)zone.Tokens / total);
            zoneBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            var cell = new Border { Background = Theme.Brush(ZoneBrush(zone.Key)), Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(3) };
            AutomationProperties.SetName(cell, $"{ZoneName(zone.Key)} {zone.Tokens}");
            Grid.SetColumn(cell, zoneBar.ColumnDefinitions.Count - 1);
            zoneBar.Children.Add(cell);
            Motion.Meter(cell, usageZonesShown.GetValueOrDefault(zone.Key), share);
            usageZonesShown[zone.Key] = share;
        }
        foreach (var zone in zones)
        {
            var percent = 100.0 * zone.Tokens / total;
            zoneRows.Children.Add(TokenRow(
                new FontIcon { Glyph = ZoneGlyph(zone.Key), FontSize = 13, Foreground = Theme.Brush(ZoneBrush(zone.Key)) },
                ZoneName(zone.Key),
                Percent(zone.Tokens, total),
                Tokens(zone.Tokens),
                percentShown: text => CountPercent(text, $"zone:{zone.Key}", percent)));
        }
    }

    private static string ZoneBrush(string key) => key switch
    {
        "file" => "Accent",
        "thinking" => "Violet",
        "shell" => "Ok",
        "tool" => "Warn",
        "skill" => "Act",
        _ => "Faint",
    };

    private static string ZoneGlyph(string key) => key switch
    {
        "file" => "\uE8A5",
        "thinking" => "\uE945",
        "shell" => "\uE756",
        "tool" => "\uE90F",
        "skill" => "\uE734",
        _ => "\uE8BD",
    };

    private static string ZoneName(string key) => key switch
    {
        "file" => Loc.T("workspace.usage_zone_file"),
        "thinking" => Loc.T("workspace.usage_zone_thinking"),
        "shell" => Loc.T("workspace.usage_zone_shell"),
        "tool" => Loc.T("workspace.usage_zone_tool"),
        "skill" => Loc.T("workspace.usage_zone_skill"),
        _ => Loc.T("workspace.usage_zone_other"),
    };

    // ---------- the breakdown: session vs setup, every row openable ----------

    private void PaintBreakdown()
    {
        if (usageShown.Context is not { } context)
        {
            breakdownRows.Children.Add(Ui.Hint(Loc.T("workspace.usage_context_none"), "Faint"));
            return;
        }
        var total = Math.Max(1, context.PartList.Sum(part => part.Tokens));
        breakdownRows.Children.Add(Ui.Section(Loc.T("workspace.usage_group_session")));
        foreach (var key in new[] { "messages", "summaries" }) AddPartRow(context, key, total);
        breakdownRows.Children.Add(Ui.Section(Loc.T("workspace.usage_group_setup")));
        foreach (var key in new[] { "system", "tools", "mcp", "skills", "memory" }) AddPartRow(context, key, total);
    }

    /// <summary>One part as an expander: icon, name, share, tokens; opened it lists what makes it up.</summary>
    private void AddPartRow(CodeContextView context, string key, long total)
    {
        var tokens = context.Part(key);
        if (tokens <= 0) return;
        var percent = 100.0 * tokens / total;
        var expander = new Expander
        {
            Header = TokenRow(
                new FontIcon { Glyph = PartGlyph(key), FontSize = 13, Foreground = Theme.Brush("Muted") },
                PartName(key),
                Percent(tokens, total),
                Tokens(tokens),
                percentShown: text => CountPercent(text, $"part:{key}", percent)),
            IsExpanded = openUsageParts.Contains(key),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = PartDetail(context, key),
        };
        expander.Expanding += (_, _) => openUsageParts.Add(key);
        expander.Collapsed += (_, _) => openUsageParts.Remove(key);
        AutomationProperties.SetAutomationId(expander, $"WorkspaceUsagePart-{key}");
        Motion.Accordion(expander);
        breakdownRows.Children.Add(expander);
    }

    private static UIElement PartDetail(CodeContextView context, string key)
    {
        var rows = new StackPanel { Spacing = 4, Padding = new Thickness(6, 2, 6, 6) };
        switch (key)
        {
            case "mcp":
                foreach (var server in context.McpList)
                    rows.Children.Add(TokenRow(new FontIcon { Glyph = "\uE774", FontSize = 12, Foreground = Theme.Brush("Muted") }, server.Name,
                        Loc.T("workspace.usage_calls", ("calls", server.Calls)), Tokens(server.Tokens), indent: 4));
                break;
            case "skills":
                foreach (var skill in context.SkillList)
                    rows.Children.Add(TokenRow(new FontIcon { Glyph = "\uE734", FontSize = 12, Foreground = Theme.Brush("Muted") }, skill.Name,
                        Loc.T("workspace.usage_calls", ("calls", skill.Calls)), Tokens(skill.Tokens), indent: 4));
                break;
            case "memory":
                foreach (var path in context.MemoryList)
                    rows.Children.Add(TokenRow(new FontIcon { Glyph = "\uE8A5", FontSize = 12, Foreground = Theme.Brush("Muted") }, path, null, "", indent: 4));
                break;
            case "messages":
                rows.Children.Add(Ui.Hint(Loc.T("workspace.usage_part_messages_detail", ("count", context.MessageCount)), "Faint"));
                break;
            case "system":
                rows.Children.Add(Ui.Hint(Loc.T("workspace.usage_part_rules"), "Faint"));
                break;
            default:
                rows.Children.Add(Ui.Hint(Loc.T("workspace.usage_part_estimate"), "Faint"));
                break;
        }
        if (rows.Children.Count == 0) rows.Children.Add(Ui.Hint(Loc.T("workspace.usage_part_estimate"), "Faint"));
        return rows;
    }

    private static string PartName(string key) => key switch
    {
        "messages" => Loc.T("workspace.usage_part_messages"),
        "summaries" => Loc.T("workspace.usage_part_summaries"),
        "system" => Loc.T("workspace.usage_part_system"),
        "tools" => Loc.T("workspace.usage_part_tools"),
        "mcp" => Loc.T("workspace.usage_part_mcp"),
        "skills" => Loc.T("workspace.usage_part_skills"),
        _ => Loc.T("workspace.usage_part_memory"),
    };

    private static string PartGlyph(string key) => key switch
    {
        "messages" => "\uE8BD",
        "summaries" => "\uE81C",
        "system" => "\uE713",
        "tools" => "\uE90F",
        "mcp" => "\uE774",
        "skills" => "\uE734",
        _ => "\uE8F1",
    };

    // ---------- the turn now ----------

    private void PaintTurn()
    {
        var running = TurnRunning;
        var newestUser = CodeTurnStats.NewestUserAt(code?.Timeline);
        // Only the newest turn's own numbers: an older frame's turn is not the turn on screen.
        var stats = CodeTurnStats.ForTurn(usageShown, newestUser);
        var since = running && DateTimeOffset.TryParse(newestUser, out var at) ? at : (DateTimeOffset?)null;
        turnClock = new TextBlock
        {
            Text = since is { } begin ? TurnClock.Format(DateTimeOffset.UtcNow - begin) : "–",
            FontSize = 13,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Foreground = Theme.Brush("Ink"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(turnClock, "WorkspaceTurnClock");
        turnRows.Children.Add(Ui.Row(8,
            Ui.Pill(Loc.T(running ? "workspace.usage_turn_running" : "workspace.usage_turn_idle"), running ? "Ok" : "Muted"),
            new TextBlock { Text = Loc.T("workspace.usage_turn_time"), FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center },
            turnClock));
        var model = OpenSessionView?.Model is { Length: > 0 } picked ? picked : Loc.T("workspace.model_default");
        turnRows.Children.Add(Ui.Hint(Loc.T("workspace.usage_turn_agent", ("agent", model), ("mode", OpenSessionView?.Mode ?? "")), "Faint"));
        turnRows.Children.Add(Ui.Row(24,
            TurnStat(Loc.T("workspace.usage_turn_edits"), stats?.Edits.ToString(CultureInfo.InvariantCulture) ?? "–", "WorkspaceTurnEdits"),
            TurnStat(Loc.T("workspace.usage_turn_errors"), stats?.Errors.ToString(CultureInfo.InvariantCulture) ?? "–", "WorkspaceTurnErrors"),
            TurnStat(Loc.T("workspace.usage_turn_price"), stats is { } turn ? CostText.Turn(turn.Tokens, turn.CostUsd, turn.UnknownCalls) : "–", "WorkspaceTurnPrice")));
    }

    /// <summary>Repaints only the turn card (its clock started or stopped), never the rest of the Usage pane.</summary>
    private void PaintTurnCard()
    {
        if (!UsageOnScreen || turnCard is null) return;
        turnRows.Children.Clear();
        PaintTurn();
    }

    private static FrameworkElement TurnStat(string label, string value, string id)
    {
        var number = new TextBlock { Text = value, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(number, id);
        var stack = new StackPanel { Spacing = 1 };
        stack.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 10, CharacterSpacing = 60, Foreground = Theme.Brush("Faint") });
        stack.Children.Add(number);
        return stack;
    }

    /// <summary>
    /// Starts or stops the turn clock for the session now; true when it changed. Nothing is touched while
    /// the tab is off screen (leaving it only stops the timer).
    /// </summary>
    private bool FollowTurnClock()
    {
        if (!UsageOnScreen)
        {
            StopTurnClock();
            return false;
        }
        var newestUser = CodeTurnStats.NewestUserAt(code?.Timeline);
        if (TurnRunning && newestUser is { Length: > 0 } && DateTimeOffset.TryParse(newestUser, out var started))
            return EnsureTurnClock(started);
        return StopTurnClock();
    }

    /// <summary>
    /// Keeps the turn clock in step without repainting the Usage pane (the chat repaints far more often).
    /// A clock that starts repaints its card (it still said "Idle") and asks for a fresh activity frame at
    /// once; one that stops because the turn ended repaints the card too.
    /// </summary>
    private void SyncTurnClock()
    {
        if (!FollowTurnClock() || !UsageOnScreen) return;
        PaintTurnCard();
        if (TurnRunning) code?.RefreshActivity();
    }

    /// <summary>
    /// The one-second clock of a running turn. Every fifth second it asks the core for a fresh activity
    /// frame, so the turn card follows the calls being made; it stops itself when the turn ends or the
    /// tab is no longer on screen. True when a new clock was started.
    /// </summary>
    private bool EnsureTurnClock(DateTimeOffset started)
    {
        if (turnTimer is not null && clockStarted == started) return false;
        turnTimer?.Stop();
        clockStarted = started;
        turnTicks = 0;
        turnTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        turnTimer.Tick += (_, _) =>
        {
            if (!TurnRunning || !UsageOnScreen)
            {
                if (StopTurnClock() && UsageOnScreen) PaintTurnCard();
                return;
            }
            if (turnClock is not null) turnClock.Text = TurnClock.Format(DateTimeOffset.UtcNow - started);
            if (++turnTicks % 5 == 0) code?.RefreshActivity();
        };
        turnTimer.Start();
        return true;
    }

    /// <summary>Stops the clock; true when one was running.</summary>
    private bool StopTurnClock()
    {
        var had = turnTimer is not null;
        turnTimer?.Stop();
        turnTimer = null;
        clockStarted = null;
        turnTicks = 0;
        turnClock = null;
        return had;
    }

    // ---------- the graph ----------

    /// <summary>
    /// The graph: x is the step (model call), y the tokens. The context of each call in the accent colour,
    /// the forecast dashed in violet, with a dot and its number at the point now and at the forecast's end.
    /// </summary>
    private void DrawUsageChart()
    {
        usagePlot.Children.Clear();
        var width = usagePlotHost.ActualWidth;
        const double height = 190, left = 46, right = 10, top = 8, bottom = 22;
        if (width < 80) return;
        usagePlot.Width = width;
        var chart = UsageChart.Of(usageShown.StepList);
        var plotWidth = Math.Max(1, width - left - right);
        var plotHeight = Math.Max(1, height - top - bottom);
        var lastStep = Math.Max(1, chart.Context.Concat(chart.Forecast).Select(point => point.Step).DefaultIfEmpty(1).Max());
        var max = chart.Max * 1.1;
        double X(double step) => lastStep <= 1 ? left + plotWidth / 2 : left + (step - 1) / (lastStep - 1) * plotWidth;
        double Y(double value) => top + plotHeight - Math.Clamp(value / max, 0, 1) * plotHeight;

        // Grid and its values: four lines, the top one the biggest number drawn.
        for (var i = 0; i <= 3; i++)
        {
            var value = chart.Max * i / 3;
            var y = Y(value);
            usagePlot.Children.Add(new Line { X1 = left, X2 = left + plotWidth, Y1 = y, Y2 = y, Stroke = Theme.Brush("Line"), StrokeThickness = 1, Opacity = i == 0 ? 1 : 0.5 });
            var label = new TextBlock { Text = Tokens((long)Math.Round(value)), FontSize = 10, Foreground = Theme.Brush("Faint") };
            Canvas.SetLeft(label, 2);
            Canvas.SetTop(label, y - 8);
            usagePlot.Children.Add(label);
        }
        // The step numbers: the first and the last (and the middle when there is room).
        foreach (var step in new[] { 1, lastStep }.Concat(lastStep > 6 ? [(1 + lastStep) / 2] : []).Distinct())
        {
            var label = new TextBlock { Text = Loc.T("workspace.usage_step", ("step", step)), FontSize = 10, Foreground = Theme.Brush("Faint") };
            Canvas.SetLeft(label, Math.Clamp(X(step) - 14, left, left + plotWidth - 30));
            Canvas.SetTop(label, height - 18);
            usagePlot.Children.Add(label);
        }
        if (chart.Empty)
        {
            var none = new TextBlock { Text = Loc.T("workspace.usage_no_steps"), FontSize = 12, Foreground = Theme.Brush("Faint") };
            Canvas.SetLeft(none, left + 8);
            Canvas.SetTop(none, top + plotHeight / 2 - 8);
            usagePlot.Children.Add(none);
            return;
        }
        Polyline Line(IEnumerable<UsagePoint> points, string brush, double thickness, bool dashed = false)
        {
            var line = new Polyline
            {
                Stroke = Theme.Brush(brush),
                StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round,
                Opacity = dashed ? 0.8 : 1,
            };
            if (dashed) line.StrokeDashArray = new DoubleCollection { 4, 3 };
            foreach (var point in points) line.Points.Add(new Windows.Foundation.Point(X(point.Step), Y(point.Value)));
            return line;
        }
        usagePlot.Children.Add(Line(chart.Forecast, "Violet", 1.6, dashed: true));
        usagePlot.Children.Add(Line(chart.Context, "Accent", 2));

        // A dot and its number where the session is now, and where the forecast ends: the two numbers
        // are placed by their measured sizes, so they never sit on each other.
        (TextBlock Label, ChartPoint Dot) Dot(UsagePoint point, string brush, bool hollow)
        {
            const double size = 8;
            Ellipse dot = hollow
                ? new Ellipse { Width = size, Height = size, Stroke = Theme.Brush(brush), StrokeThickness = 2, Fill = Theme.Brush("Panel") }
                : new Ellipse { Width = size, Height = size, Fill = Theme.Brush(brush) };
            Canvas.SetLeft(dot, X(point.Step) - size / 2);
            Canvas.SetTop(dot, Y(point.Value) - size / 2);
            usagePlot.Children.Add(dot);
            var label = new TextBlock { Text = Tokens((long)Math.Round(point.Value)), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(brush) };
            Canvas.SetLeft(label, X(point.Step) - 12);
            Canvas.SetTop(label, Y(point.Value) - 18);
            usagePlot.Children.Add(label);
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return (label, new ChartPoint(X(point.Step), Y(point.Value)));
        }
        static ChartBox BoxOf(TextBlock label) =>
            new(Canvas.GetLeft(label), Canvas.GetTop(label), label.DesiredSize.Width, label.DesiredSize.Height);
        static void Put(TextBlock label, ChartBox box)
        {
            Canvas.SetLeft(label, box.X);
            Canvas.SetTop(label, box.Y);
        }
        var bounds = new ChartBounds(left, top, left + plotWidth, top + plotHeight);
        var now = Dot(chart.Context[^1], "Accent", hollow: false);
        if (chart.Forecast.Count > 1)
        {
            var end = Dot(chart.Forecast[^1], "Violet", hollow: true);
            var (nowBox, endBox) = UsageChart.PlaceEndLabels(BoxOf(now.Label), now.Dot, BoxOf(end.Label), end.Dot, bounds);
            Put(now.Label, nowBox);
            Put(end.Label, endBox);
        }
        else
        {
            Put(now.Label, UsageChart.PlaceLabel(BoxOf(now.Label), bounds));
        }
    }

    // ---------- small pieces ----------

    /// <summary>Short token counts: 980, 12.3k, 1.2M (the chip's own way, kept in one place here).</summary>
    private static string Tokens(long value) => value >= 1_000_000
        ? (value / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M"
        : value >= 1000
            ? (value / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k"
            : value.ToString(CultureInfo.InvariantCulture);

    private static string Percent(double part, double whole) =>
        whole > 0 ? $"{Math.Round(100 * part / whole):0}%" : "–";

    /// <summary>One big number with its small upper-case label; <paramref name="shown"/> gets the number's text to count.</summary>
    private static FrameworkElement UsageStat(string label, string value, string id, Action<TextBlock>? shown = null)
    {
        var number = new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(number, id);
        shown?.Invoke(number);
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 11, CharacterSpacing = 60, Foreground = Theme.Brush("Faint") });
        stack.Children.Add(number);
        return stack;
    }

    /// <summary>Icon, name, share and tokens in one line; `indent` sets a detail row in from its parent, `percentShown` gets the share's text to count.</summary>
    private static FrameworkElement TokenRow(FrameworkElement icon, string name, string? percent, string tokens, double indent = 0, Action<TextBlock>? percentShown = null)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(indent, 2, 2, 2) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var nameText = new TextBlock { Text = name, FontSize = 13, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(nameText, 1);
        grid.Children.Add(nameText);
        if (percent is not null)
        {
            var percentText = new TextBlock { Text = percent, FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
            percentShown?.Invoke(percentText);
            Grid.SetColumn(percentText, 2);
            grid.Children.Add(percentText);
        }
        var tokensText = new TextBlock { Text = tokens, FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        Grid.SetColumn(tokensText, 3);
        grid.Children.Add(tokensText);
        return grid;
    }

    /// <summary>
    /// A percent text counting from what its slot showed last time (from 0 the first time); the slot
    /// then remembers the value drawn now, so an unchanged share does not move again.
    /// </summary>
    private void CountPercent(TextBlock text, string slot, double percent)
    {
        var from = usagePercentShown.GetValueOrDefault(slot);
        var to = Math.Round(percent);
        usagePercentShown[slot] = to;
        Motion.CountText(text, from, to, value => $"{Math.Round(value):0}%");
    }

    private static FrameworkElement LegendItem(string label, string brush, bool dashed = false)
    {
        var swatch = new Border
        {
            Width = 16,
            Height = 3,
            CornerRadius = new CornerRadius(2),
            Background = Theme.Brush(brush),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = dashed ? 0.6 : 1,
        };
        return Ui.Row(6, swatch,
            new TextBlock { Text = label, FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center });
    }
}
