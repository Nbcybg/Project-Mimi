using Microsoft.Web.WebView2.Core;
using Mimi.Core.Desktop;

namespace Mimi.App.Controls;

/// <summary>
/// Gives the app's WebView2 panes the same small right-click menu as the Electron window: text
/// commands where text can be edited or selected, never a page menu with Save as / Print / Inspect.
/// </summary>
internal static class WebContextMenu
{
    /// <summary>The terminal (xterm.js): cut/copy/paste/select all, nothing else.</summary>
    public static void TextOnly(CoreWebView2 core) => Configure(core, browser: false);

    /// <summary>The Workspace browser: text plus back/forward/reload and the two link actions.</summary>
    public static void Browser(CoreWebView2 core) => Configure(core, browser: true);

    private static void Configure(CoreWebView2 core, bool browser)
    {
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.ContextMenuRequested += (_, args) =>
        {
            var items = args.MenuItems;
            for (var index = items.Count - 1; index >= 0; index--)
            {
                var name = items[index].Name;
                if (!(TextContextMenu.IsTextCommand(name) || browser && TextContextMenu.IsBrowserCommand(name)))
                    items.RemoveAt(index);
            }
            if (items.Count == 0) args.Handled = true; // a right click on empty space shows nothing
        };
    }
}
