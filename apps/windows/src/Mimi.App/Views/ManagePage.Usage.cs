using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.Core;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;

namespace Mimi.App.Views;

/// <summary>
/// The Hub model-usage history (mockup page 3, real): a server-filtered window
/// (1h/1d/7d/30d), outcome/HTTP chips with counts, search, a summary strip, and a
/// detail popup per row whose request-headers table switches vertical/horizontal.
/// Rows arrive as the generic list's items; this view only paints them.
/// </summary>
public sealed partial class ManagePage
{
    private sealed class UsageUi
    {
        public int Hours = 24;
        /// <summary>The page of the filtered rows on screen (the server sends up to 200 rows once).</summary>
        public int Page;
        public const int PageSize = 20;
        /// <summary>A window was asked for and its rows have not arrived yet: the old window's
        /// rows must not sit under the new window's label while waiting.</summary>
        public bool AwaitingRows;
        public readonly HashSet<string> Filters = [];
        public string Query = "";
        public StackPanel? Host;
        public WrapPanel? Chips;
        public TextBlock? Summary;
        public StackPanel? RowsHost;
    }

    private readonly Dictionary<EntityList, UsageUi> usageViews = [];

    private static long UsageNum(JsonElement row, string path) =>
        row.At(path).ValueKind == JsonValueKind.Number && row.At(path).TryGetInt64(out var n) ? n : 0;

    private static string UsageOutcome(JsonElement row)
    {
        var outcome = row.S("outcome");
        if (outcome.Length > 0) return outcome;
        return row.At("httpStatus").ValueKind == JsonValueKind.Number ? (UsageNum(row, "httpStatus") >= 400 ? "fail" : "success") : "success";
    }

    /// <summary>An outcome or HTTP status as words. The values themselves stay what the core sends.</summary>
    private static string UsageWord(string key) => key switch
    {
        "success" => Loc.T("usage.outcome_success"),
        "fail" => Loc.T("usage.outcome_fail"),
        "reject" => Loc.T("usage.outcome_reject"),
        "cancel" => Loc.T("usage.outcome_cancel"),
        _ => key.Length > 0 && key.All(char.IsAsciiDigit) ? $"HTTP {key}" : key,
    };

    // inputTokens already includes cache-read tokens, so the total is in + out;
    // cache read is listed beside it, never added a second time.
    private static long UsageTotal(JsonElement row) =>
        UsageNum(row, "inputTokens") + UsageNum(row, "outputTokens");

    private string ProviderName(string providerId)
    {
        foreach (var provider in lookups.Settings.A("providers"))
            if (provider.S("id") == providerId) return provider.S("name").Length > 0 ? provider.S("name") : providerId;
        return providerId;
    }

    private void PaintUsage(EntityList list, StackPanel host)
    {
        if (!usageViews.TryGetValue(list, out var ui))
        {
            ui = new UsageUi();
            usageViews[list] = ui;
            BuildUsageChrome(list, ui, host);
        }
        if (!ReferenceEquals(ui.Host, host)) BuildUsageChrome(list, ui, host);
        // Re-asking this list (returning to the tab, the refresh button, a settings reply)
        // carries the chosen window; arriving rows are that window's, so nothing is awaited.
        list.LoadOverride = () =>
        {
            ui.AwaitingRows = true;
            return Catalog.ModelUsageLoad(ui.Hours);
        };
        ui.AwaitingRows = false;
        PaintUsageChips(list, ui);
        PaintUsageRows(list, ui);
    }

    private void BuildUsageChrome(EntityList list, UsageUi ui, StackPanel host)
    {
        ui.Host = host;
        host.Children.Clear();
        // Window segmented control (the range is asked from the server, not cut locally).
        var seg = new WrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4 };
        foreach (var (hours, label) in new[] { (1, Loc.T("usage.range_1h")), (24, Loc.T("usage.range_1d")), (168, Loc.T("usage.range_7d")), (720, Loc.T("usage.range_30d")) })
        {
            var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
            {
                Content = label, Tag = hours,
                Style = (Style)Application.Current.Resources["MimiPill"],
                IsChecked = hours == ui.Hours,
            };
            AutomationProperties.SetAutomationId(toggle, $"usage-range-{hours}");
            toggle.Checked += (_, _) =>
            {
                ui.Hours = hours;
                ui.Page = 0;
                // The old window's rows leave at once: until the new window arrives, they
                // would sit under the new window's label (the summary names ui.Hours).
                ui.AwaitingRows = true;
                ui.RowsHost?.Children.Clear();
                if (ui.Summary is not null) ui.Summary.Text = Loc.T("page.loading");
                session.Send(Catalog.ModelUsageLoad(hours));
                foreach (var other in seg.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()) other.IsChecked = other == toggle;
            };
            toggle.Unchecked += (_, _) => { if (toggle.IsChecked != true && Equals(toggle.Tag, ui.Hours)) toggle.IsChecked = true; };
            seg.Children.Add(toggle);
        }
        host.Children.Add(seg);
        ui.Chips = new WrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4 };
        AutomationProperties.SetAutomationId(ui.Chips, "usage-chips");
        host.Children.Add(ui.Chips);
        var search = new TextBox { PlaceholderText = Loc.T("usage.search_placeholder"), Text = ui.Query };
        AutomationProperties.SetAutomationId(search, "usage-search");
        search.TextChanged += (_, _) => { ui.Query = search.Text; ui.Page = 0; PaintUsageRows(list, ui); };
        host.Children.Add(search);
        ui.Summary = new TextBlock { FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(ui.Summary, "usage-summary");
        host.Children.Add(ui.Summary);
        ui.RowsHost = new StackPanel { Spacing = 2 };
        AutomationProperties.SetAutomationId(ui.RowsHost, "usage-rows");
        host.Children.Add(ui.RowsHost);
    }

    private static readonly string[] UsageFilterKeys = ["success", "fail", "reject", "cancel", "400", "402", "429", "500"];

    private void PaintUsageChips(EntityList list, UsageUi ui)
    {
        if (ui.Chips is null) return;
        ui.Chips.Children.Clear();
        foreach (var key in UsageFilterKeys)
        {
            var count = list.Rows.Count(row => key == UsageOutcome(row.Item) || row.Item.S("httpStatus") == key);
            var chip = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
            {
                Content = $"{UsageWord(key)} · {count}", Tag = key,
                Style = (Style)Application.Current.Resources["MimiPill"],
                IsChecked = ui.Filters.Contains(key),
            };
            AutomationProperties.SetAutomationId(chip, $"usage-chip-{key}");
            chip.Click += (_, _) =>
            {
                if (ui.Filters.Contains(key)) ui.Filters.Remove(key); else ui.Filters.Add(key);
                chip.IsChecked = ui.Filters.Contains(key);
                ui.Page = 0;
                PaintUsageChips(list, ui);
                PaintUsageRows(list, ui);
            };
            ui.Chips.Children.Add(chip);
        }
    }

    private IEnumerable<EntityRow> VisibleUsageRows(EntityList list, UsageUi ui)
    {
        var q = ui.Query.Trim().ToLowerInvariant();
        return list.Rows.Where(row =>
        {
            var item = row.Item;
            var key = UsageOutcome(item);
            var http = item.S("httpStatus");
            if (ui.Filters.Count > 0 && !ui.Filters.Any(f => f == key || f == http)) return false;
            return q.Length == 0 || $"{item.S("provider")}/{item.S("model")} {item.S("agent")}".ToLowerInvariant().Contains(q);
        });
    }

    private void PaintUsageRows(EntityList list, UsageUi ui)
    {
        if (ui.RowsHost is null || ui.Summary is null) return;
        // A filter/search repaint while the asked window is still on its way must not
        // resurrect the previous window's rows under the new label.
        if (ui.AwaitingRows)
        {
            ui.Summary.Text = Loc.T("page.loading");
            ui.RowsHost.Children.Clear();
            ui.RowsHost.Children.Add(new TextBlock { Text = Loc.T("page.loading"), FontSize = 12, Foreground = Brush("MimiFaintBrush"), Padding = new Thickness(8, 14, 8, 14) });
            return;
        }
        var rows = VisibleUsageRows(list, ui).ToList();
        var ok = rows.Count(row => UsageOutcome(row.Item) == "success");
        var incomplete = rows.Any(row => row.Item.B("costUnknown") && UsageOutcome(row.Item) == "success");
        var cost = rows.Where(row => !row.Item.B("costUnknown")).Sum(row => row.Item.At("costUsd").ValueKind == JsonValueKind.Number ? row.Item.GetProperty("costUsd").GetDouble() : 0);
        var rangeKey = ui.Hours switch { 1 => "usage.range_1h", 24 => "usage.range_1d", 168 => "usage.range_7d", _ => "usage.range_30d" };
        ui.Summary.Text = Loc.T("usage.summary",
            ("calls", rows.Count.ToString(CultureInfo.InvariantCulture)),
            ("pct", (rows.Count > 0 ? Math.Round(ok * 100.0 / rows.Count) : 0).ToString("0", CultureInfo.InvariantCulture)),
            ("bad", (rows.Count - ok).ToString(CultureInfo.InvariantCulture)),
            ("tokens", rows.Sum(r => UsageTotal(r.Item)).ToString("N0", CultureInfo.InvariantCulture)),
            ("cost", cost.ToString("0.0000", CultureInfo.InvariantCulture)),
            ("star", incomplete ? " *" : ""),
            ("range", Loc.T(rangeKey)));
        ui.RowsHost.Children.Clear();
        if (rows.Count == 0)
        {
            ui.RowsHost.Children.Add(new TextBlock { Text = Loc.T("usage.empty"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brush("MimiFaintBrush"), Padding = new Thickness(8, 14, 8, 14) });
            return;
        }
        var pages = Math.Max(1, (rows.Count + UsageUi.PageSize - 1) / UsageUi.PageSize);
        ui.Page = Math.Clamp(ui.Page, 0, pages - 1);
        foreach (var row in rows.Skip(ui.Page * UsageUi.PageSize).Take(UsageUi.PageSize)) ui.RowsHost.Children.Add(UsageRowButton(row));
        if (incomplete)
            ui.RowsHost.Children.Add(new TextBlock { Text = Loc.T("usage.cost_incomplete"), FontSize = 11, Foreground = Brush("MimiFaintBrush") });
        if (pages > 1) ui.RowsHost.Children.Add(UsagePager(list, ui, pages));
    }

    /// <summary>Page buttons under the rows: the server sends the window once (up to 200 rows), cut here.</summary>
    private FrameworkElement UsagePager(EntityList list, UsageUi ui, int pages)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 2) };
        var prev = new Button { Content = new FontIcon { Glyph = Ui.GlyphPrevious, FontSize = 12 }, IsEnabled = ui.Page > 0, Padding = new Thickness(12, 4, 12, 4) };
        var next = new Button { Content = new FontIcon { Glyph = Ui.GlyphNext, FontSize = 12 }, IsEnabled = ui.Page < pages - 1, Padding = new Thickness(12, 4, 12, 4) };
        AutomationProperties.SetAutomationId(prev, "usage-page-prev");
        AutomationProperties.SetAutomationId(next, "usage-page-next");
        AutomationProperties.SetName(prev, Loc.T("usage.page_prev"));
        AutomationProperties.SetName(next, Loc.T("usage.page_next"));
        var label = new TextBlock
        {
            Text = Loc.T("usage.page_of", ("page", (ui.Page + 1).ToString(CultureInfo.InvariantCulture)), ("pages", pages.ToString(CultureInfo.InvariantCulture))),
            FontSize = 12, Foreground = Brush("MimiMutedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(label, "usage-page-label");
        prev.Click += (_, _) => { if (ui.Page > 0) { ui.Page--; PaintUsageRows(list, ui); } };
        next.Click += (_, _) => { if (ui.Page < pages - 1) { ui.Page++; PaintUsageRows(list, ui); } };
        bar.Children.Add(prev);
        bar.Children.Add(label);
        bar.Children.Add(next);
        return bar;
    }

    private static string FmtWhen(string iso) =>
        DateTimeOffset.TryParse(iso, out var at) ? at.ToLocalTime().ToString("d MMM HH:mm:ss", Loc.Culture) : iso;

    private static string FmtDuration(long ms) => ms >= 1000 ? $"{ms / 1000.0:0.#} s" : $"{ms} ms";

    private Button UsageRowButton(EntityRow row)
    {
        var item = row.Item;
        var outcome = UsageOutcome(item);
        var http = item.At("httpStatus").ValueKind == JsonValueKind.Number ? UsageNum(item, "httpStatus").ToString(CultureInfo.InvariantCulture) : null;
        var httpText = http ?? UsageWord(outcome);
        var httpBrush = outcome == "success" || http == "200" ? Brush("MimiOkBrush")
            : http is "402" or "429" ? Services.Theme.Brush("Warn")
            : http is null ? Brush("MimiMutedBrush") : Brush("MimiBadBrush");
        var text = new StackPanel { Spacing = 2 };
        var line1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line1.Children.Add(new TextBlock { Text = httpText, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = httpBrush, VerticalAlignment = VerticalAlignment.Center });
        line1.Children.Add(new TextBlock { Text = item.S("model"), FontSize = 13, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("MimiInkBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        text.Children.Add(line1);
        var ttft = item.At("ttftMs").ValueKind == JsonValueKind.Number ? $"{UsageNum(item, "ttftMs"):N0} ms" : "—";
        var price = item.B("costUnknown") ? (outcome == "success" ? Loc.T("workspace.model_price_unknown") : "—") : $"${(item.At("costUsd").ValueKind == JsonValueKind.Number ? item.GetProperty("costUsd").GetDouble() : 0):0.0000}";
        text.Children.Add(new TextBlock
        {
            Text = Loc.T("usage.row_line",
                ("when", FmtWhen(item.S("createdAt"))),
                ("provider", ProviderName(item.S("provider"))),
                ("agent", item.S("agent")),
                ("ttft", ttft),
                ("total", UsageTotal(item).ToString("N0", CultureInfo.InvariantCulture)),
                ("price", price)),
            FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(Workspace.BrandTile(ProviderLogos.FamilyForModel($"{item.S("provider")}/{item.S("model")}"), item.S("model"), 26, 11.3));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 4),
            Background = Brush("MimiRaisedBrush"), CornerRadius = new CornerRadius(14),
        };
        AutomationProperties.SetAutomationId(button, $"model-usage-row-{row.Id}");
        AutomationProperties.SetName(button, $"{item.S("provider")}/{item.S("model")} {httpText}");
        button.Click += (_, _) => _ = UsageDetail(item);
        return button;
    }

    private (string Label, string Value)[] UsageKv(JsonElement row, string section)
    {
        static string N(JsonElement r, string p) => r.At(p).ValueKind == JsonValueKind.Number ? r.At(p).GetRawText() : "—";
        static string S(JsonElement r, string p) => r.S(p).Length > 0 ? r.S(p) : "—";
        var outcome = UsageOutcome(row);
        switch (section)
        {
            case "request":
                return
                [
                    (Loc.T("usage.request_id"), S(row, "requestId")),
                    (Loc.T("usage.http_status"), row.At("httpStatus").ValueKind == JsonValueKind.Number ? N(row, "httpStatus") : $"— ({UsageWord(outcome)})"),
                    (Loc.T("usage.stop_reason"), S(row, "stopReason")),
                    (Loc.T("usage.endpoint"), S(row, "endpoint")),
                    (Loc.T("usage.method"), S(row, "method")),
                    (Loc.T("usage.streaming"), row.At("streaming").ValueKind == JsonValueKind.True ? Loc.T("usage.streaming_yes") : row.At("streaming").ValueKind == JsonValueKind.False ? Loc.T("usage.streaming_no") : "—"),
                    (Loc.T("usage.protocol"), S(row, "protocol")),
                    (Loc.T("usage.product"), S(row, "product")),
                    (Loc.T("usage.ttft"), row.At("ttftMs").ValueKind == JsonValueKind.Number ? $"{UsageNum(row, "ttftMs"):N0} ms" : "—"),
                ];
            case "model":
                return
                [
                    (Loc.T("usage.model_name"), S(row, "model")),
                    (Loc.T("usage.provider"), ProviderName(row.S("provider"))),
                ];
            case "identity":
                return
                [
                    (Loc.T("usage.agent_name"), S(row, "agent")),
                    (Loc.T("usage.session"), S(row, "sessionId")),
                    (Loc.T("usage.user_agent"), S(row, "userAgent")),
                    (Loc.T("usage.location"), S(row, "location")),
                ];
            default:
                // Tokens: reasoning appears once, here; the cost is the same figure the
                // list row shows, whatever the outcome (a billed failure did cost money).
                var cost = row.B("costUnknown") ? Loc.T("usage.cost_unknown_detail") : $"${(row.At("costUsd").ValueKind == JsonValueKind.Number ? row.GetProperty("costUsd").GetDouble() : 0):0.0000}";
                return
                [
                    (Loc.T("usage.input"), N(row, "inputTokens")),
                    (Loc.T("usage.output"), N(row, "outputTokens")),
                    (Loc.T("usage.reasoning"), N(row, "reasoningTokens")),
                    (Loc.T("usage.cache_read"), N(row, "cacheReadTokens")),
                    (Loc.T("usage.cache_write"), N(row, "cacheWriteTokens")),
                    (Loc.T("usage.total_tokens"), UsageTotal(row).ToString("N0", CultureInfo.InvariantCulture)),
                    (Loc.T("usage.cost"), cost),
                ];
        }
    }

    private async Task UsageDetail(JsonElement row)
    {
        var stack = new StackPanel { Spacing = 12 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Workspace.BrandTile(ProviderLogos.FamilyForModel($"{row.S("provider")}/{row.S("model")}"), row.S("model"), 40, 17.6));
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = row.S("model"), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), TextWrapping = TextWrapping.Wrap });
        titles.Children.Add(new TextBlock { Text = $"{row.S("provider")}/{row.S("model")} · {FmtWhen(row.S("createdAt"))}", FontSize = 12, Foreground = Brush("MimiMutedBrush") });
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        var dur = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        dur.Children.Add(new TextBlock { Text = row.At("durationMs").ValueKind == JsonValueKind.Number ? FmtDuration(UsageNum(row, "durationMs")) : "—", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), HorizontalAlignment = HorizontalAlignment.Right });
        dur.Children.Add(new TextBlock { Text = Loc.T("usage.turn_time"), FontSize = 11, Foreground = Brush("MimiFaintBrush"), HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetColumn(dur, 2);
        head.Children.Add(dur);
        stack.Children.Add(head);

        void Section(string title, (string Label, string Value)[] pairs)
        {
            stack.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiFaintBrush") });
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var r = 0;
            foreach (var (label, value) in pairs)
            {
                var rowGrid = r;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = new TextBlock { Text = label, FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(k, rowGrid);
                grid.Children.Add(k);
                var v = new TextBlock { Text = value, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("MimiInkBrush"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                Grid.SetColumn(v, 1);
                Grid.SetRow(v, rowGrid);
                grid.Children.Add(v);
                r++;
            }
            stack.Children.Add(grid);
        }
        Section(Loc.T("usage.section_request"), UsageKv(row, "request"));
        Section(Loc.T("usage.section_model"), UsageKv(row, "model"));
        Section(Loc.T("usage.section_tokens"), UsageKv(row, "tokens"));
        Section(Loc.T("usage.section_identity"), UsageKv(row, "identity"));

        // Request headers: a table either way, with a vertical/horizontal switch at its head.
        var headerPairs = new List<(string, string)>();
        if (row.At("headers").ValueKind == JsonValueKind.Object)
            foreach (var header in row.At("headers").EnumerateObject())
                if (header.Value.ValueKind == JsonValueKind.String) headerPairs.Add((header.Name, header.Value.GetString() ?? ""));
        if (headerPairs.Count == 0)
            headerPairs = [("accept", "—"), ("content-type", "—"), ("user-agent", row.S("userAgent").Length > 0 ? row.S("userAgent") : "—"), ("x-opencode-session", row.S("sessionId").Length > 0 ? row.S("sessionId") : "—")];
        var headersHost = new StackPanel();
        FrameworkElement HeaderTable(bool horizontal)
        {
            var table = new Grid { ColumnSpacing = 0 };
            if (!horizontal)
            {
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var hr = 0;
                foreach (var (k, v) in headerPairs)
                {
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var key = new TextBlock { Text = k, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), Padding = new Thickness(8, 6, 8, 6) };
                    Grid.SetRow(key, hr);
                    table.Children.Add(key);
                    var value = new TextBlock { Text = v, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8, 6, 8, 6) };
                    Grid.SetColumn(value, 1);
                    Grid.SetRow(value, hr);
                    table.Children.Add(value);
                    hr++;
                }
                return new Border { BorderBrush = Brush("MimiLineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Child = new ScrollViewer { Content = table, Height = Math.Min(220, 44 + headerPairs.Count * 34), VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
            }
            var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var grid = new Grid();
            foreach (var _ in headerPairs) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = 0;
            foreach (var (k, v) in headerPairs)
            {
                var key = new TextBlock { Text = k, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInkBrush"), Padding = new Thickness(8, 6, 8, 6) };
                Grid.SetColumn(key, c);
                grid.Children.Add(key);
                var value = new TextBlock { Text = v, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8, 6, 8, 6) };
                Grid.SetColumn(value, c);
                Grid.SetRow(value, 1);
                grid.Children.Add(value);
                c++;
            }
            scroll.Content = grid;
            return new Border { BorderBrush = Brush("MimiLineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Child = scroll };
        }
        void PaintHeaders(bool horizontal) { headersHost.Children.Clear(); headersHost.Children.Add(HeaderTable(horizontal)); }
        PaintHeaders(horizontal: false);
        var headerHead = new Grid { ColumnSpacing = 8 };
        headerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var vertical = new Button { Content = Loc.T("usage.headers_vertical") };
        var horizontalBtn = new Button { Content = Loc.T("usage.headers_horizontal") };
        AutomationProperties.SetAutomationId(vertical, "usage-headers-vertical");
        AutomationProperties.SetAutomationId(horizontalBtn, "usage-headers-horizontal");
        vertical.Click += (_, _) => PaintHeaders(horizontal: false);
        horizontalBtn.Click += (_, _) => PaintHeaders(horizontal: true);
        Grid.SetColumn(vertical, 1);
        Grid.SetColumn(horizontalBtn, 2);
        headerHead.Children.Add(new TextBlock { Text = Loc.T("usage.request_headers"), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiFaintBrush"), VerticalAlignment = VerticalAlignment.Center });
        headerHead.Children.Add(vertical);
        headerHead.Children.Add(horizontalBtn);
        stack.Children.Add(headerHead);
        stack.Children.Add(headersHost);

        await ShowDialog(new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            Title = $"{row.S("provider")}/{row.S("model")}",
            Content = Scroll(stack),
            CloseButtonText = Loc.T("common.close"),
        });
    }
}
