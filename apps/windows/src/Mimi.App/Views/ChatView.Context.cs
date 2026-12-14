using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>"Status and context": one part of the chat's settings with two halves, the agent's status and what fills the context.</summary>
public sealed partial class ChatView
{
    private string statusHalf = "status";

    /// <summary>
    /// The two halves behind one switch. <paramref name="status"/> draws the status half. The breakdown is asked for
    /// only while the context half is on screen (it costs the server some work).
    /// </summary>
    private void StatusAndContext(StackPanel panel, Action repaint, Action<StackPanel> status)
    {
        panel.Children.Add(Ui.Seg<string>([("status", Loc.T("chat.half_status")), ("context", Loc.T("chat.half_context"))], statusHalf, next =>
        {
            statusHalf = next;
            repaint();
        }, "half"));
        var context = statusHalf == "context";
        if (context) statusBoxes.Clear();
        ViewModel.WantsContextDetail = context;
        if (context) ContextPanel(panel);
        else status(panel);
    }

    private void ContextPanel(StackPanel panel)
    {
        var context = ViewModel.Timeline.Context;
        if (context is not { WindowTokens: > 0 })
        {
            panel.Children.Add(Ui.Hint(Loc.T("chat.no_context_information_for_this_session")));
            return;
        }
        var used = 100.0 * context.UsedTokens / context.WindowTokens;
        panel.Children.Add(Ui.Section(Loc.T("chat.context_tokens")));
        panel.Children.Add(new ProgressBar { Maximum = 100, Value = Math.Min(100, used), Height = 5, MinHeight = 5 });
        panel.Children.Add(Ui.Mono($"{used:0.#}% · {context.UsedTokens:N0} / {context.WindowTokens:N0} tokens"));
        if (context.MaxTokens > 0) panel.Children.Add(Ui.Hint(Loc.T("chat.conversation_tokens", ("conversationTokens", $"{context.ConversationTokens:N0}"), ("maxTokens", $"{context.MaxTokens:N0}"))));

        var detail = ViewModel.ContextDetail;
        static long Number(JsonElement item, string key) => item.At(key) is { ValueKind: JsonValueKind.Number } value ? value.GetInt64() : 0;

        panel.Children.Add(Ui.Section(Loc.T("chat.cache")));
        if (detail is { } cached && Number(cached, "inputTokens") > 0)
        {
            var input = Number(cached, "inputTokens");
            var hit = Number(cached, "cachedTokens");
            panel.Children.Add(Figures(Loc.T("chat.cache_hits"), $"{hit:N0} · {100.0 * hit / input:0.#}%"));
            panel.Children.Add(Figures(Loc.T("chat.cache_misses"), $"{input - hit:N0} · {100.0 * (input - hit) / input:0.#}%"));
        }
        else panel.Children.Add(Ui.Hint(context.CacheHitPct is { } share ? Loc.T("chat.cache_hit", ("percent", $"{share:0.#}")) : Loc.T("chat.none_yet")));

        panel.Children.Add(Ui.Section(Loc.T("chat.cost")));
        panel.Children.Add(Ui.Hint(Loc.T("chat.this_sessions_cost", ("costUsd", $"{context.CostUsd:0.####}"))));

        if (detail is not { } full)
        {
            panel.Children.Add(Ui.Hint(Loc.T("chat.context_detail_waiting")));
            return;
        }

        panel.Children.Add(Ui.Section(Loc.T("chat.context_breakdown")));
        foreach (var part in full.A("parts"))
        {
            var tokens = Number(part, "tokens");
            if (tokens == 0) continue;
            var key = part.S("key");
            var label = key switch
            {
                "messages" => Loc.T("chat.part_messages"),
                "system" => Loc.T("chat.part_system"),
                "tools" => Loc.T("chat.part_tools"),
                "mcp" => Loc.T("chat.part_mcp"),
                "skills" => Loc.T("chat.part_skills"),
                "memory" => Loc.T("chat.part_memory"),
                "summaries" => Loc.T("chat.part_summaries"),
                _ => key,
            };
            if (key == "messages") label = $"{label} ({Loc.T("chat.message_count", ("count", Number(full, "messageCount")))})";
            panel.Children.Add(Figures(label, $"{100.0 * tokens / context.WindowTokens:0.#}% · {tokens:N0}"));
        }
        panel.Children.Add(Ui.Hint(Loc.T("chat.context_estimates")));

        void Listed(string section, IEnumerable<FrameworkElement> rows)
        {
            panel.Children.Add(Ui.Section(section));
            var list = rows.ToList();
            if (list.Count == 0) panel.Children.Add(Ui.Hint(Loc.T("chat.none_yet")));
            foreach (var row in list) panel.Children.Add(row);
        }

        Listed(Loc.T("chat.mcp_breakdown"), full.A("mcp").Select(server => Figures(server.S("name"),
            $"{Loc.T("chat.tool_count", ("count", Number(server, "tools")))} · {Number(server, "tokens"):N0} · {Loc.T("chat.called_times", ("count", Number(server, "calls")))}")));
        Listed(Loc.T("chat.skill_breakdown"), full.A("skills").Select(skill => Figures(skill.S("name"),
            $"{Number(skill, "tokens"):N0} · {Loc.T("chat.called_times", ("count", Number(skill, "calls")))}")));
        Listed(Loc.T("chat.saved_memory"), full.A("memory").Select(entry => (FrameworkElement)Ui.Hint(entry.S("description").Length > 0 ? $"{entry.S("path")} — {entry.S("description")}" : entry.S("path"))));
        Listed(Loc.T("chat.connectors"), full.Strings("connectors").Select(name => (FrameworkElement)Ui.Hint(name)));
        Listed(Loc.T("chat.plugins"), full.Strings("plugins").Select(name => (FrameworkElement)Ui.Hint(name)));
    }

    /// <summary>A name on the left, its figures on the right; both wrap in the narrow panel.</summary>
    private static FrameworkElement Figures(string label, string figures)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("Ink2") });
        var value = new TextBlock { Text = figures, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, Foreground = Theme.Brush("Muted") };
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        return row;
    }
}
