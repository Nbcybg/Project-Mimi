using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Services;
using Mimi.Core.Hub;
using Mimi.Core;

namespace Mimi.App.Controls;

/// <summary>
/// What an action answered, shown the way the web shows it rather than as JSON: a pack's report (agents,
/// connectors, workflows, what still needs setting up, warnings), a workflow run node by node, a list of runs,
/// and anything else as labelled rows and cards. The JSON itself is one click away.
/// </summary>
internal static class ResultView
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Field names the server uses, in the words of the web page.</summary>
    private static readonly Dictionary<string, TextKey> Labels = new()
    {
        ["ok"] = Loc.Key("result.succeeded"), ["error"] = Loc.Key("common.error"), ["errors"] = Loc.Key("common.error"), ["warnings"] = Loc.Key("result.warnings"), ["message"] = Loc.Key("result.message"),
        ["name"] = Loc.Key("common.name"), ["title"] = Loc.Key("common.display_name"), ["status"] = Loc.Key("common.status"), ["result"] = Loc.Key("result.result"), ["count"] = Loc.Key("result.count"),
        ["credentials"] = Loc.Key("common.extra_setup_needed"),
        ["createdAt"] = Loc.Key("common.created"), ["startedAt"] = Loc.Key("result.started"), ["finishedAt"] = Loc.Key("result.finished"), ["durationMs"] = Loc.Key("result.duration_ms"),
        ["items"] = Loc.Key("result.items"), ["hits"] = Loc.Key("result.matches"), ["score"] = Loc.Key("result.score"), ["text"] = Loc.Key("result.message"), ["source"] = Loc.Key("result.source"),
        ["accounts"] = Loc.Key("common.accounts"), ["connected"] = Loc.Key("common.connected"), ["lastCheckedAt"] = Loc.Key("result.last_checked"), ["saved"] = Loc.Key("common.saved"),
        ["action"] = Loc.Key("result.action"), ["why"] = Loc.Key("result.reason"), ["label"] = Loc.Key("common.name"),
    };

    // A field without a word of its own shows its name; the three lists show the thing they list.
    private static string Label(string key) => Labels.TryGetValue(key, out var label) ? Loc.T(label)
        : key is "agents" or "connectors" or "workflows" ? key[..^1] : key;

    /// <summary>The view of a reply of <paramref name="type"/> (the frame type, or "" for an HTTP answer).</summary>
    public static FrameworkElement Build(string type, JsonElement reply)
    {
        var panel = new StackPanel { Spacing = 12, MinWidth = 300 };
        try
        {
            switch (type)
            {
                case "pack-report" or "pack-remove-report":
                    PackReport(panel, reply);
                    break;
                case "search-service-tested":
                    SearchTest(panel, reply);
                    break;
                case "channel-pairing":
                    ChannelPairing(panel, reply);
                    break;
                case "pack-update-report":
                    PackUpdate(panel, reply);
                    break;
                case "skill-history":
                    SkillHistory(panel, reply);
                    break;
                case "workflow-result":
                    RunResult(panel, reply.At("result"));
                    break;
                case "workflow-node-result":
                    NodeResult(panel, reply.At("result"));
                    break;
                case "workflow-runs":
                    Runs(panel, reply);
                    break;
                default:
                    panel.Children.Add(Value(Strip(reply), 0));
                    break;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
        {
            panel.Children.Add(Ui.Hint(Loc.T("result.could_not_show_the_result", ("message", error.Message)), "Bad"));
        }
        panel.Children.Add(Raw(reply));
        return panel;
    }

    private static JsonElement Strip(JsonElement reply)
    {
        if (reply.ValueKind != JsonValueKind.Object) return reply;
        var copy = reply.Obj();
        copy.Remove("type");
        copy.Remove("reqId");
        return JsonDocument.Parse(copy.ToJsonString()).RootElement;
    }

    /// <summary>The JSON, folded away (copyable).</summary>
    private static FrameworkElement Raw(JsonElement reply)
    {
        var text = Ui.Mono(JsonSerializer.Serialize(Strip(reply), Pretty), 11);
        text.MaxLines = 400;
        var expander = new Expander
        {
            Header = Loc.T("result.view_json"),
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Motion.Accordion(expander);
        return expander;
    }

    // ---------- chat channels ----------

    private static void ChannelPairing(StackPanel panel, JsonElement reply)
    {
        var bot = reply.S("kind") == "slack" ? Loc.T("result.your_slack_app") : Loc.T("result.your_telegram_bot");
        panel.Children.Add(Ui.Hint(Loc.T("result.send_this_message_to_in_a", ("bot", bot))));
        var command = Ui.Mono(reply.S("command"), 22);
        command.IsTextSelectionEnabled = true;
        panel.Children.Add(command);
        panel.Children.Add(Ui.Hint(Loc.T("result.valid_until_do_not_send_it", ("time", Time(reply.S("expiresAt")))), "Warn"));
    }

    // ---------- a search service's test ----------

    /// <summary>One real search: its first results, or why it failed and what to do, with the service's own words under it.</summary>
    private static void SearchTest(StackPanel panel, JsonElement reply)
    {
        if (!reply.B("ok"))
        {
            panel.Children.Add(Ui.Hint(Catalog.SearchWhy(reply.S("reason")), "Bad"));
            if (reply.S("detail") is { Length: > 0 } detail) panel.Children.Add(Ui.Hint(detail, "Faint"));
            return;
        }
        panel.Children.Add(Ui.Pill(Loc.T("search.test_ok"), "Ok"));
        foreach (var result in reply.A("results"))
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock { Text = result.S("title", result.S("link")), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new TextBlock { Text = result.S("link"), FontSize = 11.5, Foreground = Theme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
            if (result.S("snippet") is { Length: > 0 } snippet) row.Children.Add(Ui.Hint(snippet));
            panel.Children.Add(row);
        }
    }

    // ---------- skills ----------

    private static void SkillHistory(StackPanel panel, JsonElement reply)
    {
        var revisions = reply.A("revisions").ToList();
        panel.Children.Add(Ui.Title(reply.S("name"), 16));
        if (revisions.Count == 0) panel.Children.Add(Ui.Hint(Loc.T("result.no_history_yet"), "Faint"));
        foreach (var revision in revisions)
        {
            var head = Ui.Row(8, new TextBlock { Text = Loc.T("result.version", ("number", revision.S("number"))), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                Ui.Hint(Loc.T("result.file_s", ("time", Time(revision.S("at"))), ("files", revision.S("files")))));
            if (revision.B("current")) head.Children.Add(Ui.Pill(Loc.T("result.in_use"), "Ok"));
            var revisionCard = new Expander
            {
                Header = head,
                Content = Ui.Mono(revision.S("body"), 12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            Motion.Accordion(revisionCard);
            panel.Children.Add(revisionCard);
        }
    }

    // ---------- packs ----------

    private static void PackUpdate(StackPanel panel, JsonElement reply)
    {
        var report = reply.At("report");
        var ok = reply.B("ok");
        var applied = reply.S("action") == "update";
        if (report.ValueKind == JsonValueKind.Object)
        {
            panel.Children.Add(Ui.Title($"{report.S("name")}  {report.S("from")} → {report.S("to")}", 16));
        }
        panel.Children.Add(Ui.Row(8, Ui.Pill(ok ? Loc.T("result.succeeded") : Loc.T("result.failed"), ok ? "Ok" : "Bad"), Ui.Hint(applied ? Loc.T("result.updated") : Loc.T("result.update_preview_nothing_changed_yet"))));
        foreach (var error in reply.A("errors")) panel.Children.Add(Line("✗", error.GetString() ?? "", "Bad"));
        var changes = report.A("changelog").ToList();
        if (changes.Count > 0)
        {
            panel.Children.Add(Ui.Section(Loc.T("result.changes_according_to_the_pack_author")));
            foreach (var entry in changes) panel.Children.Add(Line("•", $"{entry.S("version")}: {entry.S("notes")}"));
        }
        var items = report.A("items").ToList();
        if (items.Count > 0) panel.Children.Add(Ui.Section(Loc.T("result.what_happens_to_the_items_on", ("count", items.Count))));
        foreach (var item in items)
        {
            var action = item.S("action") switch { "add" => Loc.T("result.add"), "replace" => Loc.T("result.replace"), "remove" => Loc.T("common.delete"), "keep" => Loc.T("result.keep_the_current_one"), var other => other };
            var card = Card($"{item.S("kind")} {item.S("name")}", action, J.Join([item.S("detail"), item.B("usesAllFolders") ? Loc.T("result.can_work_in_every_allowed_folder") : ""], " · "));
            panel.Children.Add(card);
            if (item.S("systemPrompt") is { Length: > 0 } prompt)
            {
                var promptCard = new Expander { Header = Loc.T("result.new_instructions_of", ("name", item.S("name"))), Content = Ui.Mono(prompt, 12), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Motion.Accordion(promptCard);
                panel.Children.Add(promptCard);
            }
        }
        if (items.Count == 0 && ok) panel.Children.Add(Ui.Hint(Loc.T("result.the_new_version_changes_no_agent")));
    }

    private static void PackReport(StackPanel panel, JsonElement reply)
    {
        var report = reply.At("report");
        var action = reply.S("action") switch
        {
            "preview" => Loc.T("result.install_preview_nothing_changed_yet"),
            "install" => Loc.T("common.installed"),
            "remove-preview" => Loc.T("result.removal_preview_nothing_deleted_yet"),
            "remove" => Loc.T("result.uninstalled"),
            var other => other,
        };
        var ok = reply.B("ok");
        panel.Children.Add(Ui.Title(report.S("name") is { Length: > 0 } name ? name : report.S("id"), 16));
        panel.Children.Add(Ui.Row(8, Ui.Pill(ok ? Loc.T("result.succeeded") : Loc.T("result.failed"), ok ? "Ok" : "Bad"), Ui.Hint(action), Ui.Hint(report.S("id"), "Faint")));
        foreach (var error in reply.A("errors").Concat(report.A("errors"))) panel.Children.Add(Line("✗", error.ValueKind == JsonValueKind.String ? error.GetString()! : error.S("message"), "Bad"));

        Section(panel, "Agent", report.A("agents"), agent => Card(
            $"{(agent.S("displayName") is { Length: > 0 } shown ? shown : agent.S("name"))}",
            Act(agent.S("action")),
            J.Join([agent.A("tools").Any() ? Loc.T("result.tool_s", ("count", agent.A("tools").Count())) : "", agent.A("risky").Any() ? Loc.T("result.risky", ("list", string.Join(", ", agent.Strings("risky")))) : ""], " · ")));
        Section(panel, "Connector", report.A("connectors"), connector => Card(
            connector.S("label") is { Length: > 0 } label ? label : connector.S("key"), Act(connector.S("action")),
            connector.S("operations") is { Length: > 0 } ops ? $"{ops} operation" : ""));
        Section(panel, "Workflow", report.A("workflows"), flow => Card(
            flow.S("title") is { Length: > 0 } title ? title : flow.S("name"), Act(flow.S("action")),
            J.Join([$"{flow.S("agent")}/{flow.S("name")}", flow.S("trigger").Length > 0 ? $"trigger: {flow.S("trigger")}" : ""], " · ")));
        // Removal reports: what goes and what stays.
        foreach (var (key, title) in new[] { ("removed", Loc.T("result.to_be_removed_removed")), ("kept", Loc.T("result.kept")), ("missing", Loc.T("result.no_longer_found")) })
        {
            if (report.At(key).ValueKind == JsonValueKind.Object)
            {
                var lines = report.At(key).EnumerateObject().SelectMany(kind => kind.Value.ValueKind == JsonValueKind.Array
                    ? kind.Value.EnumerateArray().Select(item => $"{kind.Name}: {(item.ValueKind == JsonValueKind.String ? item.GetString() : item.S("name") is { Length: > 0 } n ? n : item.GetRawText())}{(item.S("reason") is { Length: > 0 } reason ? $" — {reason}" : "")}")
                    : []).ToList();
                if (lines.Count == 0) continue;
                panel.Children.Add(Ui.Section(title));
                foreach (var line in lines) panel.Children.Add(Line("•", line));
            }
        }
        var credentials = report.A("credentials").ToList();
        if (credentials.Count > 0)
        {
            panel.Children.Add(Ui.Section(Loc.T("common.extra_setup_needed")));
            foreach (var credential in credentials)
            {
                var ready = credential.B("ok");
                var line = Line(ready ? "✓" : "!", $"{credential.S("label")}{(credential.S("why") is { Length: > 0 } why ? $" — {why}" : "")}", ready ? "Ok" : "Warn");
                panel.Children.Add(line);
            }
        }
        var warnings = report.A("warnings").Concat(reply.A("warnings")).ToList();
        if (warnings.Count > 0)
        {
            panel.Children.Add(Ui.Section(Loc.T("result.warnings")));
            foreach (var warning in warnings) panel.Children.Add(Line("⚠", warning.ValueKind == JsonValueKind.String ? warning.GetString()! : warning.GetRawText(), "Warn"));
        }
    }

    private static string Act(string action) => action switch
    {
        "reuse" => Loc.T("result.use_the_existing_one"),
        "create" or "import" or "install" => Loc.T("result.create_new"),
        "update" => Loc.T("common.update"),
        "skip" => Loc.T("result.skip"),
        "remove" => Loc.T("common.delete"),
        "keep" => Loc.T("result.kept"),
        _ => action,
    };

    private static void Section(StackPanel panel, string title, IEnumerable<JsonElement> items, Func<JsonElement, FrameworkElement> card)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        panel.Children.Add(Ui.Section($"{title} ({list.Count})"));
        foreach (var item in list) panel.Children.Add(item.ValueKind == JsonValueKind.String ? Line("•", item.GetString()!) : card(item));
    }

    private static Border Card(string title, string tag, string detail)
    {
        var stack = new StackPanel { Spacing = 3 };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        head.Children.Add(name);
        if (tag.Length > 0)
        {
            var pill = Ui.Pill(tag, "Info");
            Grid.SetColumn(pill, 1);
            head.Children.Add(pill);
        }
        stack.Children.Add(head);
        if (detail.Length > 0) stack.Children.Add(Ui.Hint(detail));
        return new Border { Child = stack, Background = Theme.Brush("Raised"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7) };
    }

    private static Grid Line(string mark, string text, string brush = "Ink2")
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = mark, Foreground = Theme.Brush(brush), FontWeight = FontWeights.SemiBold });
        var body = new TextBlock { Text = text, Foreground = Theme.Brush(brush == "Ink2" ? "Ink2" : brush), TextWrapping = TextWrapping.Wrap, FontSize = 13, IsTextSelectionEnabled = true };
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        return grid;
    }

    // ---------- workflows ----------

    private static void RunResult(StackPanel panel, JsonElement result)
    {
        var ok = result.B("ok");
        panel.Children.Add(Ui.Row(8, Ui.Pill(ok ? Loc.T("result.succeeded") : result.At("suspended").ValueKind == JsonValueKind.Object ? Loc.T("result.waiting") : Loc.T("common.failed"), ok ? "Ok" : "Bad"),
            Ui.Hint(result.S("runId").Length > 0 ? Loc.T("result.run", ("runId", result.S("runId"))) : "")));
        if (result.S("result").Length > 0) panel.Children.Add(Ui.Title(result.S("result"), 14));
        if (result.At("suspended") is { ValueKind: JsonValueKind.Object } suspended)
        {
            panel.Children.Add(Ui.Hint(Loc.T("result.waiting_at_node", ("nodeId", suspended.S("nodeId")), ("reason", (suspended.S("kind") == "approval" ? Loc.T("result.waiting_for_approval_in_chat") : Loc.T("result.waiting_until", ("resumeAt", suspended.S("resumeAt")))))), "Warn"));
        }
        var nodes = result.A("nodes").ToList();
        if (nodes.Count == 0) return;
        panel.Children.Add(Ui.Section(Loc.T("result.node_count", ("count", nodes.Count))));
        foreach (var node in nodes)
        {
            var nodeOk = node.At("error").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && node.S("status") is not "error";
            var input = node.A("input").Count();
            var output = node.A("output").Count();
            var expander = new Expander
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Header = Ui.Row(8, Ui.Pill(nodeOk ? "ok" : "error", nodeOk ? "Ok" : "Bad"),
                    new TextBlock { Text = node.S("title") is { Length: > 0 } title ? title : node.S("id"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    Ui.Hint($"{node.S("type")} · {input} → {output}")),
            };
            var body = new StackPanel { Spacing = 6 };
            if (node.S("error").Length > 0) body.Children.Add(Ui.Hint(node.S("error"), "Bad"));
            if (node.S("note").Length > 0) body.Children.Add(Ui.Hint(node.S("note") == "pinned" ? Loc.T("result.using_pinned_data") : Loc.T("result.off_passed_through")));
            body.Children.Add(Items(Loc.T("result.input"), node.A("input")));
            body.Children.Add(Items(Loc.T("result.output"), node.A("output")));
            expander.Content = body;
            Motion.Accordion(expander);
            panel.Children.Add(expander);
        }
    }

    private static void NodeResult(StackPanel panel, JsonElement result)
    {
        var ok = result.B("ok");
        panel.Children.Add(Ui.Row(8, Ui.Pill(ok ? "ok" : "error", ok ? "Ok" : "Bad"), Ui.Hint(Loc.T("result.input_item_s", ("count", result.A("input").Count())))));
        if (result.S("error").Length > 0) panel.Children.Add(Ui.Hint(result.S("error"), "Bad"));
        if (result.At("outputs").ValueKind == JsonValueKind.Object)
        {
            foreach (var output in result.At("outputs").EnumerateObject())
            {
                panel.Children.Add(Items(Loc.T("result.output_2", ("name", output.Name)), output.Value.ValueKind == JsonValueKind.Array ? output.Value.EnumerateArray() : []));
            }
        }
    }

    /// <summary>Flow items ({json: …}) as a numbered list of their fields.</summary>
    public static FrameworkElement Items(string title, IEnumerable<JsonElement> items)
    {
        var list = items.ToList();
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(Ui.Section($"{title} ({list.Count})"));
        if (list.Count == 0) stack.Children.Add(Ui.Hint(Loc.T("result.none"), "Faint"));
        foreach (var (item, index) in list.Take(20).Select((item, index) => (item, index)))
        {
            var json = item.At("json").ValueKind == JsonValueKind.Undefined ? item : item.At("json");
            stack.Children.Add(Ui.Row(6, Ui.Hint($"#{index + 1}", "Faint")));
            stack.Children.Add(Value(json, 1));
        }
        if (list.Count > 20) stack.Children.Add(Ui.Hint(Loc.T("result.more_item_s", ("count", list.Count - 20)), "Faint"));
        return stack;
    }

    private static void Runs(StackPanel panel, JsonElement reply)
    {
        var runs = reply.A("runs").ToList();
        panel.Children.Add(Ui.Hint(Loc.T("result.latest_run_s", ("workflow", reply.S("workflow")), ("count", runs.Count))));
        foreach (var run in runs)
        {
            var status = run.S("status");
            panel.Children.Add(Card($"#{run.S("id")} · {Time(run.S("startedAt"))}", status switch { "ok" => Loc.T("result.succeeded"), "error" => Loc.T("common.failed"), "waiting" => Loc.T("result.waiting_2"), _ => status },
                J.Join([run.S("trigger"), run.S("result"), run.S("error"), run.S("durationMs").Length > 0 ? $"{run.S("durationMs")} ms" : ""], " · ")));
        }
        if (runs.Count == 0) panel.Children.Add(Ui.Hint(Loc.T("result.never_run"), "Faint"));
    }

    private static string Time(string iso) =>
        DateTimeOffset.TryParse(iso, out var when) ? when.ToLocalTime().ToString("d MMM HH:mm:ss", Loc.Culture) : iso;

    // ---------- anything else ----------

    /// <summary>A value as rows: objects as "label: value", lists of objects as cards, plain lists as lines.</summary>
    public static FrameworkElement Value(JsonElement value, int depth)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var grid = new Grid { ColumnSpacing = 10, RowSpacing = 5 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var row = 0;
                foreach (var property in value.EnumerateObject())
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var key = Ui.Hint(Label(property.Name));
                    key.MaxWidth = 160;
                    Grid.SetRow(key, row);
                    grid.Children.Add(key);
                    var shown = depth > 4 ? Ui.Mono(property.Value.GetRawText(), 11) : Value(property.Value, depth + 1);
                    Grid.SetRow(shown, row);
                    Grid.SetColumn(shown, 1);
                    grid.Children.Add(shown);
                    row++;
                }
                if (row == 0) return Ui.Hint("—", "Faint");
                return depth == 0 ? grid : new Border { Child = grid, BorderBrush = Theme.Brush("LineSoft"), BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0) };
            }
            case JsonValueKind.Array:
            {
                var stack = new StackPanel { Spacing = 5 };
                var items = value.EnumerateArray().ToList();
                if (items.Count == 0) return Ui.Hint(Loc.T("result.none"), "Faint");
                foreach (var item in items.Take(50))
                {
                    stack.Children.Add(item.ValueKind == JsonValueKind.Object
                        ? new Border { Child = Value(item, depth + 1), Background = Theme.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6) }
                        : Line("•", Scalar(item)));
                }
                if (items.Count > 50) stack.Children.Add(Ui.Hint(Loc.T("result.more_item_s", ("count", items.Count - 50)), "Faint"));
                return stack;
            }
            case JsonValueKind.True:
                return Ui.Pill(Loc.T("result.yes"), "Ok");
            case JsonValueKind.False:
                return Ui.Pill(Loc.T("result.no"), "Muted");
            default:
                return new TextBlock { Text = Scalar(value), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.Brush("Ink"), FontSize = 13 };
        }
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { } text && text.Length > 10 && DateTimeOffset.TryParse(text, out _) && text.Contains('T') ? Time(text) : value.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "—",
        _ => value.GetRawText(),
    };
}
