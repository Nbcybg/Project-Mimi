using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>
/// What the "…" menu of a session and the "+" of the composer do beyond the basics: fork, copy the conversation, keep the PC awake,
/// and add files to the message.
/// </summary>
internal sealed partial class Workspace
{
    private Windows.System.Display.DisplayRequest? awake;

    /// <summary>A copy of the session with what was said so far, nested under it; it opens when the core has made it.</summary>
    private void ForkSession(CodeSessionView session)
    {
        if (board is null) return;
        openCreated = true;
        board.Fork(session.Id);
    }

    /// <summary>The conversation of the open session goes to the clipboard as Markdown.</summary>
    private async Task ShareTranscript(CodeSessionView session)
    {
        var messages = code?.OpenId == session.Id && code.Timeline is { } open ? open.MessageList : [];
        var markdown = CodeTranscript.ToMarkdown(session.Title, session.Folder, messages);
        var empty = messages.Count == 0;
        if (!empty)
        {
            var package = new DataPackage();
            package.SetText(markdown);
            Clipboard.SetContent(package);
        }
        await new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = Loc.T(empty ? "workspace.menu_share" : "workspace.share_done"),
            Content = Loc.T(empty ? "workspace.share_empty" : "workspace.share_done_body"),
            CloseButtonText = Loc.T("common.close"),
        }.ShowAsync();
    }

    private static readonly Uri FeedbackPage = new("https://github.com/Nbcybg/Project-Mimi/issues/new");

    /// <summary>Opens the page where an issue is written. Nothing of the session goes with it: the person writes what they want to say.</summary>
    private static void SendFeedback() => Process.Start(new ProcessStartInfo(FeedbackPage.AbsoluteUri) { UseShellExecute = true });

    /// <summary>Only what was said: the lines of commands the agent ran are hidden (questions and errors stay).</summary>
    private ToggleMenuFlyoutItem TranscriptItem()
    {
        var item = new ToggleMenuFlyoutItem { Text = Loc.T("workspace.menu_transcript"), Foreground = Theme.Brush("Ink"), IsChecked = layout.TranscriptOnly };
        AutomationProperties.SetAutomationId(item, "WorkspaceChatMenu-transcript");
        item.Click += (_, _) =>
        {
            layout.TranscriptOnly = item.IsChecked;
            save();
            PaintChat();
        };
        return item;
    }

    /// <summary>How the next replies should be written; it goes with each message and is kept for the next time.</summary>
    private MenuFlyoutSubItem StyleMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = Loc.T("workspace.menu_output_style"), Foreground = Theme.Brush("Ink") };
        AutomationProperties.SetAutomationId(menu, "WorkspaceChatMenu-style");
        foreach (var id in ChatStyles.All)
        {
            var label = id switch
            {
                ChatStyles.Concise => Loc.T("workspace.style_concise"),
                ChatStyles.Detailed => Loc.T("workspace.style_detailed"),
                ChatStyles.Learning => Loc.T("workspace.style_learning"),
                _ => Loc.T("workspace.style_default"),
            };
            var item = new ToggleMenuFlyoutItem { Text = label, Foreground = Theme.Brush("Ink"), IsChecked = layout.OutputStyle == id };
            AutomationProperties.SetAutomationId(item, $"WorkspaceChatMenu-style-{(id.Length > 0 ? id : "default")}");
            item.Click += (_, _) =>
            {
                layout.OutputStyle = id;
                if (code is not null) code.Style = id;
                save();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Stops the screen and the PC from sleeping while the window is open and this is on. It is a choice of this window, not of a session.</summary>
    private ToggleMenuFlyoutItem KeepAwakeItem()
    {
        var item = new ToggleMenuFlyoutItem { Text = Loc.T("workspace.menu_keep_awake"), Foreground = Theme.Brush("Ink"), IsChecked = awake is not null };
        AutomationProperties.SetAutomationId(item, "WorkspaceChatMenu-awake");
        item.Click += (_, _) =>
        {
            if (item.IsChecked)
            {
                awake = new Windows.System.Display.DisplayRequest();
                awake.RequestActive();
            }
            else
            {
                awake?.RequestRelease();
                awake = null;
            }
        };
        return item;
    }

    /// <summary>The "+" of the composer: the files picked are named in the message (full paths), for the agent to read.</summary>
    private async Task AttachFiles()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        var names = files.Select(file => file.Path.Contains(' ') ? $"\"{file.Path}\"" : file.Path);
        var before = composer.Text.TrimEnd();
        composer.Text = (before.Length > 0 ? before + "\n" : "") + string.Join(" ", names) + " ";
        composer.Focus(FocusState.Programmatic);
        composer.SelectionStart = composer.Text.Length;
    }
}
