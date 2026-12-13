using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;

namespace Mimi.App.Controls;

/// <summary>
/// The skills, MCP servers, connectors and tools of one conversation, grouped by kind, each with where it stands:
/// used, on, off, or installed but not given. The plain tools are many, so they stay folded until asked for.
/// </summary>
internal static class CapabilityList
{
    public static string StateLabel(CapabilityState state) => state switch
    {
        CapabilityState.Used => Loc.T("tools.used"),
        CapabilityState.On => Loc.T("tools.on"),
        CapabilityState.Off => Loc.T("tools.off"),
        _ => Loc.T("tools.available"),
    };

    private static string StateBrush(CapabilityState state) => state switch
    {
        CapabilityState.Used => "Info",
        CapabilityState.On => "Ok",
        CapabilityState.Off => "Warn",
        _ => "Muted",
    };

    /// <summary>"2 used · 5 on": the line that stands for the whole list.</summary>
    public static string Summary(IReadOnlyList<Capability> items) =>
        Loc.T("tools.summary",
            ("used", items.Count(item => item.State == CapabilityState.Used)),
            ("on", items.Count(item => item.State is CapabilityState.Used or CapabilityState.On)));

    public static void Fill(StackPanel panel, IReadOnlyList<Capability> items)
    {
        panel.Children.Add(Ui.Hint(Summary(items)));
        foreach (var kind in new[] { CapabilityKind.Skill, CapabilityKind.Mcp, CapabilityKind.Connector, CapabilityKind.Tool })
        {
            var group = items.Where(item => item.Kind == kind).ToList();
            var title = kind switch
            {
                CapabilityKind.Skill => Loc.T("tools.skills"),
                CapabilityKind.Mcp => Loc.T("tools.mcp"),
                CapabilityKind.Connector => Loc.T("tools.connectors"),
                _ => Loc.T("tools.tools"),
            };
            var rows = new StackPanel { Spacing = 2 };
            foreach (var item in group) rows.Children.Add(Row(item));
            var head = Ui.Section($"{title} ({group.Count})");
            panel.Children.Add(head);
            if (group.Count == 0)
            {
                panel.Children.Add(Ui.Hint(Loc.T("tools.none"), "Faint"));
                continue;
            }
            if (kind == CapabilityKind.Tool)
            {
                rows.Visibility = Visibility.Collapsed;
                var show = Ui.Button(Loc.T("tools.show"), () => { }, "ghost", "tools-show");
                show.Click += (_, _) =>
                {
                    var open = rows.Visibility != Visibility.Visible;
                    rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                    show.Content = Loc.T(open ? "tools.hide" : "tools.show");
                };
                panel.Children.Add(show);
            }
            panel.Children.Add(rows);
        }
    }

    private static Grid Row(Capability item)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, Foreground = Theme.Brush(item.State is CapabilityState.Used or CapabilityState.On ? "Ink" : "Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (item.Description.Length > 0)
        {
            words.Children.Add(new TextBlock { Text = item.Description, FontSize = 11, Foreground = Theme.Brush("Faint"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        row.Children.Add(words);
        var state = Ui.Pill(StateLabel(item.State), StateBrush(item.State));
        Grid.SetColumn(state, 1);
        row.Children.Add(state);
        AutomationProperties.SetAutomationId(words, $"capability-{item.Name}");
        return row;
    }
}
