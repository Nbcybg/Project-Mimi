using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.Core.Chat;
using Mimi.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Mimi.Core;

namespace Mimi.App.Views;

/// <summary>
/// What the web's composer does besides typing (app.js): the "@…" members list of a group, a picture or
/// file pasted from the clipboard goes in as an attachment, and Esc on an empty box stops the reply.
/// </summary>
public sealed partial class ChatView
{
    private StackPanel? mentionList;
    private Border? mentionBox;

    /// <summary>Called once from the constructor, after InitializeComponent.</summary>
    private void SetUpComposer()
    {
        mentionList = new StackPanel { Spacing = 1 };
        mentionBox = new Border
        {
            Child = mentionList,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MimiRaisedBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MimiLineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(mentionBox, "MentionList");
        if (ComposerBox.Parent is Panel composer) composer.Children.Insert(0, mentionBox);
        // The draft is synced by hand, both ways, and never written back with the value the box
        // already holds: a programmatic .Text assignment during Thai composition (ำ of จำ คำ นำ)
        // cancels it and the box stops taking input — the x:Bind TwoWay echo used to do exactly that.
        Composer.TextChanged += (_, _) =>
        {
            if (!string.Equals(Composer.Text, ViewModel.Draft, StringComparison.Ordinal)) ViewModel.Draft = Composer.Text;
            RenderMention();
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.Title)) RefreshComposerHint();
            // After the x:Bind of Busy has run (it would hide the button while a message still waits).
            if (args.PropertyName is nameof(ChatViewModel.Busy) or nameof(ChatViewModel.HasPending) or nameof(ChatViewModel.CanStop)) DispatcherQueue.TryEnqueue(SyncStopButton);
            if (args.PropertyName != nameof(ChatViewModel.Draft)) return;
            if (string.Equals(Composer.Text, ViewModel.Draft, StringComparison.Ordinal)) return;
            Composer.Text = ViewModel.Draft;
            Composer.Select(ViewModel.Draft.Length, 0);
        };
        if (ViewModel.Draft.Length > 0)
        {
            Composer.Text = ViewModel.Draft;
            Composer.Select(ViewModel.Draft.Length, 0);
        }
        Composer.SelectionChanged += (_, _) => RenderMention();
        Composer.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            // A click on a name moves the focus there first; the list goes once the focus is elsewhere.
            if (FocusManager.GetFocusedElement(XamlRoot) is not Button { Tag: "mention" or "slash" }) HideMention();
        });
        Composer.Paste += OnComposerPaste;
        Messages.ContainerContentChanging += OnPendingContainer;
        SyncStopButton();
        RefreshComposerHint();
    }

    /// <summary>
    /// WP2b: the stop button shows while a turn runs <em>or</em> a message still waits. The XAML
    /// binds it to Busy alone, so the waiting case is set here.
    /// </summary>
    private void SyncStopButton() => StopButton.Visibility = ViewModel.CanStop ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// WP2b: a waiting send needs its cancel button in every state ("sending…", "queued…",
    /// "retrying…"), but the pending template only shows buttons for a failed send and the XAML
    /// is outside this work's files. The button is added to the row when its container is made.
    /// </summary>
    private void OnPendingContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not PendingItem) return;
        var container = args.ItemContainer;
        // The row's template is applied after this event: look again once the layout pass is done.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (container is not ListViewItem row || row.Content is not PendingItem) return;
            AddPendingCancel(row);
        });
    }

    private void AddPendingCancel(ListViewItem row)
    {
        if (PendingBubble(row) is not { } bubble) return;
        // A failed row has its own "send again / back to the box" (back to the box cancels the same way).
        var failed = row.Content is PendingItem { HasFailed: true };
        if (bubble.Children.OfType<Button>().FirstOrDefault(button => button.Tag as string == "cancel-pending") is { } known)
        {
            known.Visibility = failed ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        if (failed) return;
        var cancel = new Button
        {
            Content = Loc.T("chat.cancel_send"),
            FontSize = 12,
            Padding = new Thickness(10, 3, 10, 3),
            Tag = "cancel-pending",
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(cancel, "CancelPending");
        cancel.Click += (_, _) =>
        {
            if (row.Content is PendingItem current) ViewModel.CancelPending(current.ClientId);
            FocusComposer();
        };
        bubble.Children.Add(cancel);
    }

    /// <summary>The stack of a pending bubble (the parent of its message text).</summary>
    private static StackPanel? PendingBubble(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is Controls.MessageText)
            {
                for (var up = VisualTreeHelper.GetParent(node); up is not null; up = VisualTreeHelper.GetParent(up))
                {
                    if (up is StackPanel panel) return panel;
                }
                return null;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    /// <summary>
    /// ข้อความของงานแรก (ตัวช่วยตั้งค่าขั้น "ลองเลย" กับการ์ดงานของหน้าแชตว่าง — งาน 5): อยู่ในช่องพิมพ์แล้ว
    /// ตัวช่องเรียงท้ายข้อความและได้โฟกัส — ไม่เรียก Send ผู้ใช้อ่านตรวจก่อนแล้วกดส่งเอง
    /// ข้อความที่พิมพ์ค้างไว้ในแชตนี้ไม่ถูกเขียนทับ: ข้อความของงานต่อท้ายให้
    /// </summary>
    public void PrefillComposer(string text)
    {
        var kept = ViewModel.Draft;
        if (kept.Trim().Length > 0 && !kept.EndsWith(text, StringComparison.Ordinal)) text = $"{kept.TrimEnd()}\r\r{text}";
        Composer.Text = text;
        Composer.Select(text.Length, 0);
        FocusComposer();
    }

    private bool MentionShown => mentionBox?.Visibility == Visibility.Visible;

    private void HideMention()
    {
        if (mentionBox is not null) mentionBox.Visibility = Visibility.Collapsed;
    }

    private void RenderMention()
    {
        if (mentionList is null || mentionBox is null) return;
        RefreshComposerHint();
        // "/ชื่อสกิล" ต้นข้อความมาแทนรายการ @ชื่อ เมื่ออยู่ในโหมดคำสั่งลัด (app.js renderMention)
        var slash = ViewModel.SlashOptions(Composer.Text, Composer.SelectionStart);
        IReadOnlyList<(string Name, string Shown)> options = slash.Count > 0 ? [] : ViewModel.MentionOptions(Composer.Text, Composer.SelectionStart);
        mentionList.Children.Clear();
        foreach (var name in slash)
        {
            var row = Row("slash", $"/{name}", "", $"/{name}");
            row.Click += (_, _) => PickSlash(name);
            mentionList.Children.Add(row);
        }
        foreach (var (name, shown) in options)
        {
            var row = Row("mention", shown, $"@{name}", $"{shown} @{name}");
            row.Click += (_, _) => PickMention(name);
            mentionList.Children.Add(row);
        }
        mentionBox.Visibility = slash.Count > 0 || options.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>แถวหนึ่งของรายการเหนือช่องพิมพ์: ชื่อที่เห็น และคำใบ้จาง ๆ (สกิลหรือ @ชื่อ)</summary>
    private Button Row(string tag, string shown, string faint, string name)
    {
        var row = new Button
        {
            Tag = tag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = mentionList!.Children.Count == 0 ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MimiAccentSoftBrush"] : null,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = shown, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MimiInkBrush"] },
                    new TextBlock { Text = faint, FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MimiFaintBrush"], VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetName(row, name);
        return row;
    }

    private void PickMention(string name)
    {
        if (Mentions.At(Composer.Text, Composer.SelectionStart) is not { } typing) return;
        var (text, caret) = Mentions.Apply(Composer.Text, Composer.SelectionStart, typing.Start, name);
        Composer.Text = text;
        Composer.Select(caret, 0);
        HideMention();
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>เติม "/ชื่อสกิล " ไว้ต้นข้อความ (สกิลของ agent ที่เปิดแชตอยู่)</summary>
    private void PickSlash(string name)
    {
        var (text, caret) = Mentions.SlashApply(Composer.Text, Composer.SelectionStart, name);
        Composer.Text = text;
        Composer.Select(caret, 0);
        HideMention();
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>คำใบ้ใต้ช่องพิมพ์: บอกว่าพิมพ์ "/ชื่อสกิล" ได้เมื่อ agent ในแชตนี้มีสกิล (เหมือนเว็บ)</summary>
    private void RefreshComposerHint()
    {
        QueueToggle.IsChecked = ViewModel.CtrlEnterQueues;
        var hint = ViewModel.EnterHint;
        ComposerHint.Text = ViewModel.HasSkillCommands ? $"{hint} · {Loc.T("chat.type_slash_skill_name_to_run_the")}" : hint;
    }

    /// <summary>Keys the composer handles before the text box: Tab/Enter pick the first name of the list, Esc closes it or stops the reply.</summary>
    private bool ComposerKey(KeyRoutedEventArgs e)
    {
        if (MentionShown && e.Key is VirtualKey.Tab or VirtualKey.Enter)
        {
            if (ViewModel.SlashOptions(Composer.Text, Composer.SelectionStart) is [var skill, ..])
            {
                PickSlash(skill);
                return true;
            }
            if (ViewModel.MentionOptions(Composer.Text, Composer.SelectionStart) is [var first, ..])
            {
                PickMention(first.Name);
                return true;
            }
        }
        if (e.Key != VirtualKey.Escape) return false;
        if (MentionShown)
        {
            HideMention();
            return true;
        }
        if (ViewModel.EscapeStops(Composer.Text))
        {
            // WP2b: the first Esc takes the newest waiting message back (its words land in the box),
            // the next one stops the answer.
            ViewModel.Escape();
            return true;
        }
        return false;
    }

    /// <summary>Ctrl+V of files or a picture (a screenshot, a copied image) attaches them instead of pasting text.</summary>
    private async void OnComposerPaste(object sender, TextControlPasteEventArgs e)
    {
        var to = ViewModel.Target;
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true;
            await UploadAll((await content.GetStorageItemsAsync()).OfType<StorageFile>().ToList(), to);
            return;
        }
        if (!content.Contains(StandardDataFormats.Bitmap) || content.Contains(StandardDataFormats.Text)) return;
        e.Handled = true;
        try
        {
            var reference = await content.GetBitmapAsync();
            using var source = await reference.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(source);
            using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            using var png = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, png);
            encoder.SetSoftwareBitmap(pixels);
            await encoder.FlushAsync();
            var bytes = new byte[png.Size];
            png.Seek(0);
            await png.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
            await SendPictures([new Picture($"pasted-{DateTime.Now:yyyyMMdd-HHmmss}.png", "image/png", bytes)], to);
        }
        catch (Exception error)
        {
            ViewModel.Error = Loc.T("chat.could_not_paste_the_picture", ("message", error.Message));
        }
    }
}
