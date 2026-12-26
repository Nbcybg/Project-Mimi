using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>
/// The composer's extensions menu: which MCP servers and which skills there are, and which of them the chat may use. The lists are
/// the core's (the same ones as the Hub); each entry is a switch, and what is switched off is remembered with the layout and sent
/// with every message of a code session, where the core takes it away from that message's run. A switch never gives a session
/// something it does not have.
/// </summary>
internal sealed partial class Workspace
{
    private readonly Action<string>? showHub;

    /// <summary>The button of the menu: a puzzle piece, like the extensions of the design.</summary>
    private Button ExtensionsButton()
    {
        var button = Picker(Ui.Row(5, new FontIcon { Glyph = "\uEA86", FontSize = 14, Foreground = Theme.Brush("Muted") }, extensionsCount), "WorkspaceExtensions", Loc.T("workspace.ext_tip"), chevron: false);
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Top };
        var open = false;
        var shown = "";
        // The lists are read when the menu opens, and asked again then; answers that come while it is open fill it again,
        // but only when they say something new: filling closes the submenu under the pointer and loses the click.
        menu.Opening += (_, _) =>
        {
            open = true;
            shown = ExtensionLists();
            FillExtensions(menu);
            lookups?.Refresh();
        };
        menu.Closed += (_, _) => open = false;
        if (lookups is not null)
        {
            void Changed() => DispatcherQueue.TryEnqueue(() =>
            {
                var now = ExtensionLists();
                if (!open || now == shown) return;
                shown = now;
                FillExtensions(menu);
            });
            lookups.Changed += Changed;
            Closed += (_, _) => lookups.Changed -= Changed;
        }
        button.Flyout = menu;
        PaintExtensionsCount();
        if (lookups is not null) lookups.Changed += () => DispatcherQueue.TryEnqueue(PaintExtensionsCount);
        return button;
    }

    /// <summary>What the core's two lists say now, to tell an answer with news from one without.</summary>
    private string ExtensionLists() =>
        string.Join('\n', (lookups?.Items("skills") ?? []).Concat(lookups?.Items("mcp") ?? []).Select(item => item.GetRawText()));

    private readonly TextBlock extensionsCount = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Every skill and MCP server with where it stands for the open session: used, on or switched off.</summary>
    private IReadOnlyList<Capability> SessionCapabilities()
    {
        var calls = (code?.Timeline?.Lines() ?? []).OfType<CodeLine.Command>().Select(line => new ToolCallSeen(
            line.Name, line.Line.StartsWith(line.Name, StringComparison.Ordinal) ? line.Line[line.Name.Length..].Trim() : line.Line));
        return Capabilities.Of(lookups?.Items("skills") ?? [], lookups?.Items("mcp") ?? [], null, null, calls, layout.OffExtensions);
    }

    private void PaintExtensionsCount()
    {
        var on = SessionCapabilities().Count(item => item.Kind != CapabilityKind.Tool && item.State is CapabilityState.Used or CapabilityState.On);
        extensionsCount.Text = on > 0 ? on.ToString() : "";
        extensionsCount.Foreground = Theme.Brush("Muted");
        extensionsCount.Visibility = on > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FillExtensions(MenuFlyout menu)
    {
        menu.Items.Clear();
        var state = SessionCapabilities();
        var used = state.Where(item => item.State == CapabilityState.Used).ToList();
        menu.Items.Add(Quiet(used.Count == 0 ? Loc.T("tools.none_used") : Loc.T("tools.used_list", ("list", string.Join(", ", used.Select(item => item.Name)))), "WorkspaceExtensions-used"));
        menu.Items.Add(new MenuFlyoutSeparator());
        string Marked(string shown, CapabilityKind kind, string name) =>
            used.Any(item => item.Kind == kind && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) ? $"{shown} · {Loc.T("tools.used")}" : shown;
        var servers = (lookups?.Items("mcp") ?? []).Where(server => server.B("enabled")).ToList();
        var skills = lookups?.Items("skills") ?? [];

        var mcp = new MenuFlyoutSubItem { Text = Loc.T("workspace.ext_mcp", ("count", servers.Count.ToString())), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(mcp, "WorkspaceExtensions-mcp");
        if (servers.Count == 0) mcp.Items.Add(Quiet(Loc.T("workspace.ext_none_mcp"), "WorkspaceExtensions-mcp-none"));
        foreach (var server in servers)
        {
            var name = server.S("name");
            var shown = server.S("title") is { Length: > 0 } title ? title : name;
            if (server.S("error") is { Length: > 0 }) shown = Loc.T("workspace.ext_error", ("name", shown));
            mcp.Items.Add(Switch(Marked(shown, CapabilityKind.Mcp, name), ExtensionChoice.Mcp(name), $"WorkspaceMcp-{name}"));
        }
        mcp.Items.Add(new MenuFlyoutSeparator());
        mcp.Items.Add(MenuEntry(Loc.T("workspace.ext_manage_mcp"), "WorkspaceExtensions-manage-mcp", () => showHub?.Invoke("nodes")));

        var skill = new MenuFlyoutSubItem { Text = Loc.T("workspace.ext_skills", ("count", skills.Count.ToString())), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(skill, "WorkspaceExtensions-skills");
        if (skills.Count == 0) skill.Items.Add(Quiet(Loc.T("workspace.ext_none_skills"), "WorkspaceExtensions-skills-none"));
        foreach (var entry in skills)
        {
            var name = entry.S("name");
            skill.Items.Add(Switch(Marked(name, CapabilityKind.Skill, name), ExtensionChoice.Skill(name), $"WorkspaceSkill-{name}"));
        }
        skill.Items.Add(new MenuFlyoutSeparator());
        skill.Items.Add(MenuEntry(Loc.T("workspace.ext_manage_skills"), "WorkspaceExtensions-manage-skills", () => showHub?.Invoke("skills")));

        menu.Items.Add(mcp);
        menu.Items.Add(skill);
    }

    /// <summary>A switch of one extension: ticked while it is on.</summary>
    private ToggleMenuFlyoutItem Switch(string text, string key, string id)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, Foreground = Theme.Brush("Ink"), IsChecked = ExtensionChoice.IsOn(layout.OffExtensions, key) };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) =>
        {
            ExtensionChoice.Toggle(layout.OffExtensions, key);
            save();
            PaintExtensionsCount();
        };
        return item;
    }

    /// <summary>A line of a menu that is not a choice (an empty list); readable, unlike a disabled item in the dark theme.</summary>
    private static MenuFlyoutItem Quiet(string text, string id)
    {
        var item = new MenuFlyoutItem { Text = text, Foreground = Theme.Brush("Faint") };
        AutomationProperties.SetAutomationId(item, id);
        return item;
    }
}
