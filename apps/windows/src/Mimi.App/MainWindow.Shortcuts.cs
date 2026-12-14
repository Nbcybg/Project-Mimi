using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mimi.Core;
using Windows.System;

namespace Mimi.App;

/// <summary>The keys that work from every page, and the list of them (Ctrl+/ or the ☰ menu).</summary>
public sealed partial class MainWindow
{
    private const VirtualKey Comma = (VirtualKey)188;
    private const VirtualKey Slash = (VirtualKey)191;

    private void SetUpShortcuts()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action act, bool signedOut = false)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                if (signedOut || CurrentPage != Page.Connect) act();
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }

        Add(VirtualKey.K, VirtualKeyModifiers.Control, app.ShowSearch);
        Add(VirtualKey.N, VirtualKeyModifiers.Control, app.StartNewChat);
        Add(VirtualKey.H, VirtualKeyModifiers.Control, app.ShowChats);
        Add(VirtualKey.I, VirtualKeyModifiers.Control, app.ShowInbox);
        Add(VirtualKey.W, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, app.ShowWorkspace);
        Add(Comma, VirtualKeyModifiers.Control, () => app.ShowManage(Page.MimiSettings));
        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, () =>
        {
            if (BackButton.Visibility == Visibility.Visible) app.Back();
        });
        Add(VirtualKey.F1, VirtualKeyModifiers.None, () => app.ShowHelp(), signedOut: true);
        Add(Slash, VirtualKeyModifiers.Control, () => _ = ShowShortcuts(), signedOut: true);
    }

    private void OnShortcuts(object sender, RoutedEventArgs e) => _ = ShowShortcuts();

    private bool shortcutsOpen;

    private async Task ShowShortcuts()
    {
        // Only one dialog can be open in a window.
        if (shortcutsOpen || DialogRoot is not { } root) return;
        (string Keys, string Does)[] rows =
        [
            ("Ctrl+N", Loc.T("shortcuts.new_chat")),
            ("Ctrl+K", Loc.T("shortcuts.search")),
            ("Ctrl+H", Loc.T("shortcuts.chats")),
            ("Ctrl+I", Loc.T("shortcuts.inbox")),
            ("Ctrl+,", Loc.T("shortcuts.settings")),
            ("Ctrl+Shift+W", Loc.T("shortcuts.workspace")),
            ("Alt+←", Loc.T("shortcuts.back")),
            ("F1", Loc.T("shortcuts.help")),
            ("Ctrl+/", Loc.T("shortcuts.this_list")),
            ("Enter / Shift+Enter", Loc.T("shortcuts.send")),
            ("Ctrl+Enter", Loc.T("shortcuts.send_other")),
            ("Ctrl+S / Ctrl+O", Loc.T("shortcuts.files")),
            ("Ctrl+B / Ctrl+Shift+B", Loc.T("shortcuts.panels")),
            ("Ctrl+1…9", Loc.T("shortcuts.tabs")),
            ("Ctrl+Z / Ctrl+Y", Loc.T("shortcuts.flow_undo")),
        ];
        var list = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Length; i++)
        {
            list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var keys = new TextBlock { Text = rows[i].Keys, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight };
            var does = new TextBlock { Text = rows[i].Does, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(keys, i);
            Grid.SetRow(does, i);
            Grid.SetColumn(does, 1);
            list.Children.Add(keys);
            list.Children.Add(does);
        }
        var dialog = new ContentDialog
        {
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = root,
            RequestedTheme = Services.Theme.Element,
            Title = Loc.T("shortcuts.title"),
            Content = new ScrollViewer { Content = list },
            CloseButtonText = Loc.T("common.close"),
        };
        AutomationProperties.SetAutomationId(dialog, "shortcuts-dialog");
        shortcutsOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is already open: the keys do nothing this time.
        }
        finally
        {
            shortcutsOpen = false;
        }
    }
}
