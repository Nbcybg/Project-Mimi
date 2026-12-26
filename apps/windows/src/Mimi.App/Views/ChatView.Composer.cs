using System.Collections.Specialized;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;
using Mimi.Core.Hub;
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
    private Controls.SlashList? slashList;
    private Border? mentionBox;
    /// <summary>A newer show or hide of the @ list cancels the one queued before it.</summary>
    private int mentionGeneration;
    /// <summary>The @ list is fading away: a new list takes it back, another hide lets it finish.</summary>
    private bool mentionLeaving;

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
        slashList = new Controls.SlashList();
        slashList.Picked += PickSlash;
        // By name, not ComposerBox.Parent: that is still empty while the view is being built.
        ComposerArea.Children.Insert(0, mentionBox);
        ComposerArea.Children.Insert(0, slashList);
        // Files dropped on the box would be refused by the box itself and never reach the chat.
        Composer.AllowDrop = false;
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
            var focused = FocusManager.GetFocusedElement(XamlRoot);
            if (focused is not Button { Tag: "mention" }) HideMention();
            if (!ReferenceEquals(focused, Composer)) slashList?.Hide();
        });
        Composer.Paste += OnComposerPaste;
        Messages.ContainerContentChanging += OnPendingContainer;
        // A chip that joins the staged files pops in (a removal is animated by UnstageChip itself).
        ViewModel.Staged.CollectionChanged += OnStagedChanged;
        SyncStopButton();
        RefreshComposerHint();
    }

    // ---------- the staged attachment chips: popping in, and shrinking away with the gap closing ----------

    /// <summary>The chips already shrinking away: a second press on one does nothing.</summary>
    private readonly HashSet<AttachmentView> leavingChips = [];

    private void OnStagedChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action != NotifyCollectionChangedAction.Add || !Controls.Motion.Micro) return;
        foreach (var added in args.NewItems?.OfType<AttachmentView>() ?? []) PopChipWhenMeasured(added);
    }

    /// <summary>Waits for the chip's container to be laid out, then pops it in (the container does not exist before).</summary>
    private void PopChipWhenMeasured(AttachmentView file)
    {
        void TryPop(object? sender, object e)
        {
            if (!ViewModel.Staged.Contains(file))
            {
                StagedChips.LayoutUpdated -= TryPop;
                return;
            }
            if (StagedChips.ContainerFromItem(file) is not FrameworkElement chip) return;
            StagedChips.LayoutUpdated -= TryPop;
            Controls.Motion.ChipIn(chip);
        }
        StagedChips.LayoutUpdated += TryPop;
    }

    /// <summary>
    /// Takes a staged file away: its chip shrinks and fades, the chips after it slide into the gap, and the
    /// list changes once it is gone. With motion off (or no chip on screen) it goes at once, as before.
    /// </summary>
    private void UnstageChip(AttachmentView file)
    {
        var chip = Controls.Motion.Micro ? StagedChips.ContainerFromItem(file) as FrameworkElement : null;
        if (chip is null)
        {
            ViewModel.Unstage(file);
            return;
        }
        if (!leavingChips.Add(file)) return; // already shrinking away
        var after = StagedChips.Items.OfType<AttachmentView>()
            .SkipWhile(item => !Equals(item, file)).Skip(1)
            .Select(item => StagedChips.ContainerFromItem(item)).OfType<FrameworkElement>().ToList();
        Controls.Motion.ChipOut(chip, after, () =>
        {
            leavingChips.Remove(file);
            ViewModel.Unstage(file);
        });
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
        if (mentionBox is null) return;
        if (mentionBox.Visibility != Visibility.Visible || !Controls.Motion.Micro)
        {
            mentionBox.Visibility = Visibility.Collapsed;
            return;
        }
        if (mentionLeaving) return;
        mentionLeaving = true;
        var token = ++mentionGeneration;
        Controls.Motion.PopupOut(mentionBox, () =>
        {
            if (token != mentionGeneration) return;
            mentionLeaving = false;
            mentionBox.Visibility = Visibility.Collapsed;
        });
    }

    private void RenderMention()
    {
        if (mentionList is null || mentionBox is null) return;
        RefreshComposerHint();
        // "/" at the start of the message is a command or a skill; it takes the place of the @ list.
        var slash = Mentions.SlashTyping(Composer.Text, Composer.SelectionStart);
        if (slash is null) slashList?.Hide();
        else slashList?.Show(SlashMenu.Filter(SlashChoices(), slash));
        IReadOnlyList<(string Name, string Shown)> options = slash is not null ? [] : ViewModel.MentionOptions(Composer.Text, Composer.SelectionStart);
        if (options.Count == 0)
        {
            HideMention();
            return;
        }
        var wasShown = MentionShown && !mentionLeaving;
        // A fade still on its way must not hide the list again once it is back.
        mentionGeneration++;
        mentionLeaving = false;
        mentionList.Children.Clear();
        foreach (var (name, shown) in options)
        {
            var row = Row("mention", shown, $"@{name}", $"{shown} @{name}");
            row.Click += (_, _) => PickMention(name);
            mentionList.Children.Add(row);
        }
        mentionBox.Visibility = Visibility.Visible;
        // Typing to filter rebuilds the rows: only a list that was not on screen arrives.
        if (!wasShown)
        {
            Controls.Motion.PopupIn(mentionBox, Controls.Motion.PopupSide.Bottom);
            Controls.Motion.PopupRows(mentionList.Children.OfType<FrameworkElement>().ToList(), Controls.Motion.PopupSide.Bottom);
        }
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

    /// <summary>What "/" offers: the app's commands, the skills this chat's agents have, then the installed ones they do not.</summary>
    private List<SlashItem> SlashChoices()
    {
        var items = new List<SlashItem> { new(SlashKind.Command, "new", Loc.T("slash.cmd_new")) };
        if (ViewModel.CanPickModel) items.Add(new(SlashKind.Command, "model", Loc.T("slash.cmd_model")));
        items.Add(new(SlashKind.Command, "attach", Loc.T("slash.cmd_attach")));
        items.Add(new(SlashKind.Command, "tools", Loc.T("slash.cmd_tools")));
        items.Add(new(SlashKind.Command, "help", Loc.T("slash.cmd_help")));
        var mine = ViewModel.ChatSkills();
        var installed = App.Instance?.ConnectorLookups?.Items("skills") ?? [];
        foreach (var name in mine)
        {
            var entry = installed.FirstOrDefault(skill => skill.S("name") == name);
            items.Add(new(SlashKind.Skill, name, entry.ValueKind == System.Text.Json.JsonValueKind.Object ? entry.S("description") : "", State: Loc.T("slash.ready")));
        }
        foreach (var skill in installed)
        {
            var name = skill.S("name");
            if (name.Length == 0 || mine.Contains(name)) continue;
            items.Add(new(SlashKind.Skill, name, skill.S("description"), Ready: false, State: Loc.T("slash.not_given")));
        }
        return items;
    }

    private void PickSlash(SlashItem item)
    {
        // A skill the agent does not have cannot run: its form is where it is switched on.
        if (item.Kind == SlashKind.Skill && !item.Ready)
        {
            app?.ShowManage(Page.Agents);
            return;
        }
        if (item.Kind == SlashKind.Skill)
        {
            var (text, caret) = Mentions.SlashApply(Composer.Text, Composer.SelectionStart, item.Name);
            Composer.Text = text;
            Composer.Select(caret, 0);
            Composer.Focus(FocusState.Programmatic);
            return;
        }
        Composer.Text = "";
        switch (item.Name)
        {
            case "new": ViewModel.NewSession(); break;
            case "model": modelList.Flyout.ShowAt(Composer); break;
            case "attach": _ = AttachFiles(); break;
            case "tools": OpenToolsPage(); break;
            case "help": app?.ShowHelp(); break;
        }
    }

    /// <summary>คำใบ้ใต้ช่องพิมพ์: บอกว่าพิมพ์ "/ชื่อสกิล" ได้เมื่อ agent ในแชตนี้มีสกิล (เหมือนเว็บ)</summary>
    private void RefreshComposerHint()
    {
        QueueToggle.IsChecked = ViewModel.CtrlEnterQueues;
        var hint = ViewModel.EnterHint;
        ComposerHint.Text = $"{hint} · {Loc.T("slash.hint")}";
        // The switch says what the keys do now and that a press turns them round.
        ToolTipService.SetToolTip(QueueToggle, $"{hint}\n{Loc.T("chat.ctrl_enter_toggle")}");
    }

    /// <summary>Keys the composer handles before the text box: Tab/Enter pick the first name of the list, Esc closes it or stops the reply.</summary>
    private bool ComposerKey(KeyRoutedEventArgs e)
    {
        // Shift+Enter is still a new line while a list is up.
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!(shift && e.Key == VirtualKey.Enter) && slashList?.Key(e.Key) == true) return true;
        if (MentionShown && e.Key is VirtualKey.Tab or VirtualKey.Enter)
        {
            if (ViewModel.MentionOptions(Composer.Text, Composer.SelectionStart) is [var first, ..])
            {
                PickMention(first.Name);
                return true;
            }
        }
        // ↑ in an empty box brings the last message sent back, to edit it (nothing is deleted or sent).
        if (e.Key == VirtualKey.Up && Composer.Text.Length == 0 && !MentionShown && slashList?.Shown != true && RecallLastSent()) return true;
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

    /// <summary>↑ in an empty box: the last message the person sent goes back into it for editing.</summary>
    private bool RecallLastSent()
    {
        if (ViewModel.Items.OfType<MessageItem>().LastOrDefault(message => message.IsUser && message.Text.Trim().Length > 0) is not { } last) return false;
        Composer.Text = last.Text;
        Composer.Select(Composer.Text.Length, 0);
        return true;
    }

    /// <summary>Puts text in the box at the caret (a paste taken over to tell a picture from the text beside it).</summary>
    private void InsertAtCaret(string text)
    {
        if (text.Length == 0) return;
        var at = Composer.SelectionStart;
        var end = at + Composer.SelectionLength;
        Composer.Text = Composer.Text[..at] + text + Composer.Text[end..];
        Composer.Select(at + text.Length, 0);
    }

    /// <summary>
    /// Ctrl+V: text goes to the box itself; files and a picture from the clipboard go in as attachments.
    /// A picture copied from a browser or Word comes with HTML beside it, so <see cref="ClipboardPaste"/>
    /// decides which of the two the clipboard really holds. Nothing here writes over the draft, so a paste
    /// while an answer streams loses no words.
    /// </summary>
    private async void OnComposerPaste(object sender, TextControlPasteEventArgs e)
    {
        try
        {
            var content = Clipboard.GetContent();
            var hasFiles = content.Contains(StandardDataFormats.StorageItems);
            var hasPicture = content.Contains(StandardDataFormats.Bitmap);
            if (!hasFiles && !hasPicture) return; // plain text: the box pastes it
            // Taken over now: after the first wait the box would already have pasted the text.
            e.Handled = true;
            var hasText = content.Contains(StandardDataFormats.Text);
            var text = hasText && hasPicture && !hasFiles ? await content.GetTextAsync() : null;
            if (ClipboardPaste.Choose(hasFiles, hasPicture, hasText, text) == PasteKind.Text)
            {
                if (text is not null) InsertAtCaret(text);
                return;
            }
            var to = ViewModel.Target;
            if (hasFiles)
            {
                await UploadAll((await content.GetStorageItemsAsync()).OfType<StorageFile>().ToList(), to);
                return;
            }
            await PastePicture(content, to);
        }
        catch (Exception error)
        {
            ViewModel.Error = Loc.T("chat.could_not_paste", ("message", error.Message));
        }
    }

    /// <summary>A picture on the clipboard becomes a PNG and goes through the same review as other pictures (keep, caption).</summary>
    private async Task PastePicture(DataPackageView content, AttachTarget to)
    {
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
            var name = $"pasted-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            if (bytes.Length > MaxAttachmentBytes)
            {
                ViewModel.Error = Loc.T("chat.is_larger_than_25_mb", ("name", name));
                return;
            }
            await SendPictures([new Picture(name, "image/png", bytes)], to);
        }
        catch (Exception error)
        {
            ViewModel.Error = Loc.T("chat.could_not_paste_the_picture", ("message", error.Message));
        }
    }
}
