using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>"Skills and tools" of the chat on screen: what its agents have, what is on and what was used.</summary>
public sealed partial class ChatView
{
    private IReadOnlyList<Capability> ChatCapabilities()
    {
        var lookups = App.Instance?.ConnectorLookups;
        var tools = new List<string>();
        foreach (var name in ViewModel.Chat?.AgentNames ?? [])
        {
            if (stage?.Agent(name) is { } agent) tools.AddRange(agent.A("tools").Select(tool => tool.GetString() ?? ""));
        }
        return Capabilities.Of(
            lookups?.Items("skills") ?? [],
            lookups?.Items("mcp") ?? [],
            ViewModel.ChatSkills(),
            tools.Where(tool => tool.Length > 0).Distinct().ToList(),
            ViewModel.ToolCallsSeen,
            connectors: lookups?.Items("connectors") ?? [],
            connections: lookups?.Items("connections") ?? []);
    }

    private void ToolsPanel(StackPanel panel)
    {
        CapabilityList.Fill(panel, ChatCapabilities());
        panel.Children.Add(Ui.Button(Loc.T("tools.manage_agent"), () => app?.ShowManage(Page.Agents), "ghost", "tools-manage-agent"));
        panel.Children.Add(Ui.Button(Loc.T("tools.manage_hub"), () => app?.ShowManage(Page.Hub), "ghost", "tools-manage-hub"));
    }

    private void OpenToolsPage()
    {
        App.Instance?.ConnectorLookups.Refresh();
        // A wide window keeps the floating panel: "/tools" there opens its tools tab, not a full page.
        if (ActualWidth >= SettingsPageBelow) OpenRail("tools", RailButton);
        else OpenSettingsPage("tools");
    }
}
