using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Mimi.App.Views;
using Windows.System;

namespace Mimi.App;

/// <summary>The keys that work from every page, and the list of them (Ctrl+/, the ☰ menu).</summary>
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
        // F1 is the guide everywhere; on the guide itself it is free, so there it opens the shortcut list.
        Add(VirtualKey.F1, VirtualKeyModifiers.None, () =>
        {
            if (CurrentPage == Page.Help) _ = ShowShortcuts();
            else app.ShowHelp();
        }, signedOut: true);
        Add(Slash, VirtualKeyModifiers.Control, () => _ = ShowShortcuts(), signedOut: true);
    }

    /// <summary>The chat's Enter / Ctrl+Enter setting: the list says which of the two queues behind an answer.</summary>
    private bool CtrlEnterQueues => Mimi.Core.ViewModels.ChatViewModel.SwapsKeys(app.Session?.UiValue("mimi.ctrlEnterQueue"));

    private Task ShowShortcuts() => DialogRoot is { } root ? ShortcutDialog.ShowAsync(root, CtrlEnterQueues) : Task.CompletedTask;

    private void OnShortcuts(object sender, RoutedEventArgs e) => _ = ShowShortcuts();
}
