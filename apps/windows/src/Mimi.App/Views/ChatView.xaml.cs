using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Audio;
using Mimi.Core;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Mimi.App.Views;

/// <summary>Chooses how a row of the conversation looks.</summary>
public sealed partial class RowSelector : DataTemplateSelector
{
    public DataTemplate? Message { get; set; }
    public DataTemplate? Pending { get; set; }
    public DataTemplate? Live { get; set; }
    public DataTemplate? Note { get; set; }
    public DataTemplate? Permission { get; set; }
    public DataTemplate? Task { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        TaskItem => Task,
        MessageItem => Message,
        PendingItem => Pending,
        LiveItem => Live,
        NoteItem => Note,
        PermissionItem => Permission,
        _ => Note,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>Chooses how a part of a streaming answer looks: text, a tool row, a file.</summary>
public sealed partial class PartSelector : DataTemplateSelector
{
    public DataTemplate? Text { get; set; }
    public DataTemplate? Tool { get; set; }
    public DataTemplate? File { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        ToolRow => Tool,
        FileItem => File,
        _ => Text,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

public sealed partial class ChatView : UserControl
{
    private readonly VoiceRecorder recorder = new();
    private Microsoft.UI.Xaml.DispatcherTimer? recordingClock;
    private AttachTarget recordingFor;
    private readonly Func<nint> window;

    public ChatView(ChatViewModel viewModel, Func<nint> window)
    {
        ViewModel = viewModel;
        this.window = window;
        InitializeComponent();
        SetUpComposer();
        // The words of the chat screen follow the app's language, also when it changes while the chat is open.
        void Words()
        {
            CharacterButton.Content = Loc.T("ตัวละคร");
            RailButton.Content = Loc.T("ข้อมูล");
            Composer.PlaceholderText = Loc.T("พิมพ์ข้อความ…");
            OlderNote.Text = Loc.T("กำลังดู session เก่า");
            BackToLatestLink.Content = Loc.T("กลับไป session ล่าสุด");
            LoadOlderLink.Content = Loc.T("โหลดข้อความก่อนหน้า");
        }
        Words();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(Words);
        viewModel.Grew += () => DispatcherQueue.TryEnqueue(ScrollDown);
        // Leaving the chat the recording belongs to (back, another chat, signing out) stops the microphone.
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.ChatId) && recorder.Recording && ViewModel.ChatId != recordingFor.ChatId) StopRecordingAndKeep();
        };
        // The web's emoji panel (feature-chat.js EMOJIS).
        EmojiGrid.ItemsSource = new[]
        {
            "😀", "😄", "😁", "😅", "😂", "🙂", "😉", "😊", "😍", "😘", "😜", "🤪", "🤔", "🤨", "😐", "😴",
            "😢", "😭", "😤", "😡", "🥺", "😱", "🤯", "😎", "🥳", "🤗", "🤭", "🙄", "😬", "🤫", "🫡", "🤝",
            "👍", "👎", "👏", "🙏", "💪", "✌️", "🤞", "👌", "👋", "🫶", "❤️", "🧡", "💛", "💚", "💙", "💜",
            "💔", "✨", "🎉", "🎊", "🔥", "⭐", "🌟", "💯", "✅", "❌", "⚠️", "❓", "❗", "⏰", "📌", "📎",
            "💡", "📝", "📚", "💰", "🛒", "🍜", "🍕", "🍰", "☕", "🍺", "🎮", "🎵", "🎬", "⚽", "🚗", "✈️",
            "🏠", "🌧️", "☀️", "🌙", "🐶", "🐱", "🌸", "🌈", "🎁", "🫠", "🤖", "👻",
        };
        viewModel.JumpRequested += key => DispatcherQueue.TryEnqueue(() =>
        {
            if (ViewModel.Items.FirstOrDefault(item => item.Key == key) is { } row) Messages.ScrollIntoView(row, ScrollIntoViewAlignment.Leading);
        });
    }

    public ChatViewModel ViewModel { get; }

    private static bool solo;
    private static bool showPrompt;
    private static double textSize = 14;

    public static HorizontalAlignment Side(bool user) => user ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    // app.css .user / .tx: 14px corners with a 4px tail on the speaker's side; padding 8px 13px / 8px 12px.
    // The character screen (.solo .tx / .user): round bubbles, 16px / 18px, padding 10px 14px / 9px 15px.
    public static CornerRadius BubbleRadius(bool user) => solo ? new CornerRadius(user ? 18 : 16) : user ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(4, 14, 14, 14);
    public static Thickness BubblePadding(bool user) => solo ? (user ? new Thickness(15, 9, 15, 9) : new Thickness(14, 10, 14, 10)) : user ? new Thickness(13, 8, 13, 8) : new Thickness(12, 8, 12, 8);
    public static CornerRadius UserRadius() => BubbleRadius(true);
    public static CornerRadius AgentRadius() => BubbleRadius(false);
    public static Thickness UserPadding() => BubblePadding(true);
    public static Thickness AgentPadding() => BubblePadding(false);
    public static double ChatTextSize() => textSize;
    /// <summary>The send button exists only when there is something to send (web .box.empty #send).</summary>
    public static Visibility SendVisibility(bool canSend, bool busy) => canSend && !busy ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>On the character screen the microphone gives way to send once there is text.</summary>
    public static Visibility MicVisibility(bool canSend, bool busy) => !solo || (!canSend && !busy) ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility PromptVisibility() => showPrompt ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility ToolsVisibility(bool hasTools) => hasTools && showPrompt ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility HelperVisibility(string helper) => showPrompt && !string.IsNullOrEmpty(helper) ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>
    /// The streaming bubble hides while its only content is hidden tool rows ("แสดง prompt" off):
    /// the web's tool rows are not part of the text bubble, so nothing is left behind there.
    /// </summary>
    public static Visibility LiveBubbleVisibility(IReadOnlyList<object> parts, bool thinking) =>
        showPrompt || thinking || parts.Any(part => part is not ToolRow) ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>
    /// A stored agent message whose only content is tool lines disappears whole when "แสดง prompt" is off
    /// (no empty bubble, no name, no time — the web leaves nothing visible behind either).
    /// </summary>
    public static Visibility MessageBlockVisibility(bool isUser, bool hasText, bool hasFiles, bool hasApproval, bool hasQuote, bool hasForwarded) =>
        isUser || showPrompt || hasText || hasFiles || hasApproval || hasQuote || hasForwarded ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>The bubble colours, changed in place while the character screen is on (web .solo .tx / .user).</summary>
    public static Brush Bubble(bool user) => (Brush)Application.Current.Resources[user ? "MimiChatUserBrush" : "MimiChatTxBrush"];
    public static Brush BubbleLine(bool user) => (Brush)Application.Current.Resources[user ? "MimiChatUserLineBrush" : "MimiChatTxLineBrush"];
    public static Brush InkFor(bool user) => (Brush)Application.Current.Resources[user ? "MimiChatUserInkBrush" : "MimiChatInkBrush"];
    // The same brushes in templates whose row has no side property: a literal argument in x:Bind
    // inside a DataTemplate does not compile, so these are separate no-argument functions.
    public static Brush UserBubble() => (Brush)Application.Current.Resources["MimiChatUserBrush"];
    public static Brush UserBubbleLine() => (Brush)Application.Current.Resources["MimiChatUserLineBrush"];
    public static Brush AgentBubble() => (Brush)Application.Current.Resources["MimiChatTxBrush"];
    public static Brush AgentBubbleLine() => (Brush)Application.Current.Resources["MimiChatTxLineBrush"];
    public static Brush UserInk() => (Brush)Application.Current.Resources["MimiChatUserInkBrush"];
    public static Brush UserTime() => (Brush)Application.Current.Resources["MimiChatUserTimeBrush"];
    public static Brush TimeFor(bool user) => (Brush)Application.Current.Resources[user ? "MimiChatUserTimeBrush" : "MimiChatTimeBrush"];
    /// <summary>In the character screen the agent's name and face are not over the picture (web .solo .gmsg .nm).</summary>
    public static Visibility NameRow(bool user) => user || solo ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>The same for the streaming row, whose x:Bind cannot take a literal argument.</summary>
    public static Visibility AgentNameRow() => NameRow(false);
    public static Brush NoteBrush(bool bad) => (Brush)Application.Current.Resources[bad ? "MimiBadBrush" : "MimiMutedBrush"];
    public static Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>Several pins: the list; one pin: unpin it.</summary>
    public static string PinsGlyph(bool many) => many ? "" : "";

    // The words of the rows' buttons (x:Bind in a template takes no literal argument, so one function each).
    public static string WordApprove() => Loc.T("อนุมัติ");
    public static string WordReject() => Loc.T("ปฏิเสธ");
    public static string WordAllowOnce() => Loc.T("อนุญาตครั้งนี้");
    public static string WordAllowMore() => Loc.T("อนุญาต…");
    public static string WordForTask() => Loc.T("ตลอดงานนี้");
    public static string WordForSession() => Loc.T("ตลอด session นี้");
    public static string WordAlways() => Loc.T("อนุญาตเสมอ");
    public static string WordDeny() => Loc.T("ไม่อนุญาต");
    // "หยุดชั่วคราว" is also a task's state ("paused"); the button is a verb, so it has its own English.
    public static string WordPause() => Loc.Language == "en" ? "Pause" : "หยุดชั่วคราว";
    public static string WordResume() => Loc.T("ทำต่อ");
    public static string WordCancel() => Loc.T("ยกเลิก");
    public static string WordPutBack() => Loc.T("ย้อนไฟล์กลับ");

    public void FocusComposer() => Composer.Focus(FocusState.Programmatic);

    private void ScrollDown()
    {
        if (ViewModel.Items.Count > 0) Messages.ScrollIntoView(ViewModel.Items[^1], ScrollIntoViewAlignment.Leading);
        QueueBubbleFade();
    }

    private void OnComposerKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && CancelRecording())
        {
            e.Handled = true;
            return;
        }
        if (ComposerKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != VirtualKey.Enter) return;
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (shift) return;
        e.Handled = true;
        // ระหว่าง AI กำลังตอบ: Enter = แทรก (หยุดคำตอบแล้วถามต่อทันที) · Ctrl+Enter = เข้าคิวรอคำตอบจบ (core ต่อคิวเอง)
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        ViewModel.Send(queued: ctrl);
    }

    private static T Tagged<T>(object sender) => (T)((FrameworkElement)sender).Tag;

    private void OnApprove(object sender, RoutedEventArgs e) => ViewModel.Approve(Tagged<MessageItem>(sender).Approval!.Id, true);
    private void OnReject(object sender, RoutedEventArgs e) => ViewModel.Approve(Tagged<MessageItem>(sender).Approval!.Id, false);
    private void OnAllowOnce(object sender, RoutedEventArgs e) => ViewModel.Answer(Tagged<PermissionItem>(sender).Request.Id, true, "once");
    private void OnAllowTask(object sender, RoutedEventArgs e) => ViewModel.Answer(Tagged<PermissionItem>(sender).Request.Id, true, "task");
    private void OnAllowSession(object sender, RoutedEventArgs e) => ViewModel.Answer(Tagged<PermissionItem>(sender).Request.Id, true, "session");
    private void OnAllowAlways(object sender, RoutedEventArgs e) => ViewModel.Answer(Tagged<PermissionItem>(sender).Request.Id, true, "always");
    private void OnDeny(object sender, RoutedEventArgs e) => ViewModel.Answer(Tagged<PermissionItem>(sender).Request.Id, false);
    private void OnUnstage(object sender, RoutedEventArgs e) => ViewModel.Unstage(Tagged<AttachmentView>(sender));

    // ---------- emoji, task cards, sessions, the chat menu ----------

    private void OnEmoji(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not string emoji) return;
        var at = Composer.SelectionStart;
        var text = Composer.Text;
        Composer.Text = text[..at] + emoji + text[(at + Composer.SelectionLength)..];
        Composer.SelectionStart = at + emoji.Length;
        EmojiFlyout.Hide();
        FocusComposer();
    }

    private void OnTaskPause(object sender, RoutedEventArgs e) => ViewModel.TaskControl(Tagged<TaskItem>(sender).Id, "pause");
    private void OnTaskResume(object sender, RoutedEventArgs e) => ViewModel.TaskControl(Tagged<TaskItem>(sender).Id, "resume");
    private void OnTaskCancel(object sender, RoutedEventArgs e) => ViewModel.TaskControl(Tagged<TaskItem>(sender).Id, "cancel");
    private void OnTaskUndo(object sender, RoutedEventArgs e) => ViewModel.TaskUndo(Tagged<TaskItem>(sender).Id);

    private static MenuFlyoutItem Item(string text, Action act)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => act();
        return item;
    }

    private void OnSessionsOpening(object sender, object e)
    {
        SessionsMenu.Items.Clear();
        SessionsMenu.Items.Add(Item(Loc.T("+ เริ่ม session ใหม่"), ViewModel.NewSession));
        if (ViewModel.SessionChoices.Count > 0) SessionsMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (id, label, current) in ViewModel.SessionChoices.Take(40))
        {
            var entry = new ToggleMenuFlyoutItem { Text = label, IsChecked = current };
            entry.Click += (_, _) => ViewModel.OpenSession(id);
            SessionsMenu.Items.Add(entry);
        }
    }

    /// <summary>The chat's menu: read aloud by itself, rename / members, download as CSV, delete.</summary>
    private void OnChatMenuOpening(object sender, object e)
    {
        ChatMenu.Items.Clear();
        var speak = new ToggleMenuFlyoutItem { Text = Loc.T("อ่านออกเสียงคำตอบอัตโนมัติ"), IsChecked = ViewModel.AutoSpeak };
        speak.Click += (_, _) => ViewModel.AutoSpeak = speak.IsChecked;
        ChatMenu.Items.Add(speak);
        ChatMenu.Items.Add(Item(Loc.T(ViewModel.Chat?.Kind == "group" ? "แก้ชื่อและสมาชิกกลุ่ม…" : "แก้ชื่อแชต…"), () => _ = EditChat()));
        ChatMenu.Items.Add(Item(Loc.T("ดาวน์โหลดแชตนี้ (CSV)"), () => _ = App.Instance?.Download($"/api/export/chat/{ViewModel.ChatId}.csv", $"mimi-chat-{ViewModel.ChatId}.csv")));
        ChatMenu.Items.Add(new MenuFlyoutSeparator());
        ChatMenu.Items.Add(Item(Loc.T("ลบแชตนี้…"), () => _ = DeleteChat()));
    }

    private async Task EditChat()
    {
        if (ViewModel.Chat is not { } chat) return;
        var title = new TextBox { Header = "ชื่อแชต (ว่าง = ใช้ชื่อสมาชิก)", Text = chat.Title };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(title);
        var boxes = new List<(CheckBox Box, string Name)>();
        if (chat.Kind == "group")
        {
            content.Children.Add(new TextBlock { Text = "สมาชิก (คนแรกตอบเมื่อไม่ได้ @ ใคร)", FontSize = 12 });
            var members = chat.AgentNames.ToList();
            foreach (var (name, shown) in ViewModel.AllAgents.OrderBy(agent => members.IndexOf(agent.Name) is var at && at >= 0 ? at : 999))
            {
                var box = new CheckBox { Content = shown, IsChecked = members.Contains(name) };
                boxes.Add((box, name));
                content.Children.Add(box);
            }
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = chat.Kind == "group" ? "แก้กลุ่ม" : "แก้ชื่อแชต",
            Content = new ScrollViewer { Content = content, MaxHeight = 480 },
            PrimaryButtonText = "บันทึก",
            CloseButtonText = "ยกเลิก",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (chat.Kind == "group")
        {
            // Fewer than two members cannot be saved: the button waits, so nothing typed is thrown away.
            void Check() => dialog.IsPrimaryButtonEnabled = boxes.Count(entry => entry.Box.IsChecked == true) >= 2;
            foreach (var (box, _) in boxes)
            {
                box.Checked += (_, _) => Check();
                box.Unchecked += (_, _) => Check();
            }
            Check();
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var chosen = boxes.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.Name).ToList();
        if (chat.Kind == "group" && chosen.Count < 2)
        {
            ViewModel.Error = "กลุ่มต้องมีสมาชิกอย่างน้อย 2 ตัว";
            return;
        }
        ViewModel.UpdateChat(title.Text.Trim(), chat.Kind == "group" ? chosen : null);
    }

    private async Task DeleteChat()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Loc.T("ลบแชตนี้?"),
            Content = new TextBlock { Text = Loc.T("ข้อความและ session ทั้งหมดของแชตนี้จะหายไป (agent ยังอยู่)"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.T("ลบ"),
            CloseButtonText = Loc.T("ยกเลิก"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        ViewModel.DeleteChat();
        App.Instance?.ShowChats();
    }

    // ---------- message menu (feature-chat.js: love, react, reply, forward, copy, pin; app.js rewind) ----------

    private void OnMessageContext(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: MessageItem message }) return;
        args.Handled = true;
        var menu = MessageMenu(message);
        if (args.TryGetPosition(sender, out var point)) menu.ShowAt(sender, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt((FrameworkElement)sender);
    }

    private void OnMessageMore(object sender, RoutedEventArgs e) => MessageMenu(Tagged<MessageItem>(sender)).ShowAt((FrameworkElement)sender);

    /// <summary>A tap/click on the bubble opens the same actions as the ⋯ button (web's touch .sel bar).</summary>
    private void OnMessageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MessageItem message }) return;
        if (e.OriginalSource is Microsoft.UI.Xaml.Documents.Hyperlink) return;
        MessageMenu(message).ShowAt((FrameworkElement)sender);
    }

    private MenuFlyout MessageMenu(MessageItem message)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, Action act)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => act();
            return item;
        }
        menu.Items.Add(Item(message.Loved ? $"❤️ {Loc.T("เลิกถูกใจ")}" : $"🤍 {Loc.T("ถูกใจ")}", () => ViewModel.React(message.Id, ChatViewModel.Love)));
        var react = new MenuFlyoutSubItem { Text = $"😊 {Loc.T("รีแอ็กชัน")}" };
        foreach (var emoji in ChatViewModel.QuickReactions)
        {
            react.Items.Add(Item(message.ReactionList.Contains(emoji) ? $"{emoji}  ({Loc.T("เอาออก")})" : emoji, () => ViewModel.React(message.Id, emoji)));
        }
        menu.Items.Add(react);
        menu.Items.Add(Item($"↩ {Loc.T("ตอบกลับ")}", () =>
        {
            ViewModel.ReplyTo(message.Id);
            FocusComposer();
        }));
        var forward = new MenuFlyoutSubItem { Text = $"↪ {Loc.T("ส่งต่อ")}" };
        foreach (var (id, title) in ViewModel.ForwardTargets) forward.Items.Add(Item(title, () => ViewModel.Forward(message.Id, id)));
        if (forward.Items.Count == 0) forward.Items.Add(new MenuFlyoutItem { Text = Loc.T("ไม่มีแชตอื่นให้ส่งต่อ"), IsEnabled = false });
        menu.Items.Add(forward);
        if (message.HasText) menu.Items.Add(Item($"⧉ {Loc.T("คัดลอกข้อความ")}", () => Copy(ViewModel.TextOf(message.Id))));
        if (!message.IsUser && message.HasText) menu.Items.Add(Item($"🔊 {Loc.T("อ่านออกเสียง")}", () => ViewModel.Speak(message.Id)));
        menu.Items.Add(Item($"📌 {Loc.T(message.Pinned ? "เลิกปักหมุด" : "ปักหมุด")}", () => ViewModel.TogglePin(message.Id)));
        if (message.IsUser)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item($"⟲ {Loc.T("ย้อนกลับมาแก้ไข")}", () => _ = AskRewind(message.Id)));
        }
        return menu;
    }

    private void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        ViewModel.Info = Loc.T("คัดลอกแล้ว");
    }

    private async Task AskRewind(long id)
    {
        if (ViewModel.RewindProblem(id) is { } problem)
        {
            ViewModel.Error = problem;
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Loc.T("ย้อนบทสนทนากลับไปก่อนข้อความนี้?"),
            Content = new TextBlock
            {
                Text = Loc.T("ข้อความนี้และทุกอย่างหลังจากนี้จะถูกซ่อน แล้วข้อความจะกลับมาอยู่ในช่องพิมพ์ให้แก้ไขส่งใหม่ (ไฟล์ที่ agent แก้ไปจะถูกย้อนกลับเท่าที่ทำได้ ส่วนสิ่งที่จำไว้แล้วจะไม่ถูกย้อน)"),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Loc.T("ย้อนกลับ"),
            CloseButtonText = Loc.T("ยกเลิก"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        ViewModel.Rewind(id);
        FocusComposer();
    }

    /// <summary>A reaction chip under a bubble: clicking it takes the reaction back.</summary>
    private void OnReactionChip(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string emoji } chip) return;
        for (DependencyObject? node = chip; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ItemsControl { Tag: MessageItem message })
            {
                ViewModel.React(message.Id, emoji);
                return;
            }
        }
    }

    private void OnPinsMore(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.ManyPins)
        {
            if (ViewModel.Pins.Count == 1) ViewModel.Unpin(ViewModel.Pins[0].Id);
            return;
        }
        var list = new StackPanel { Spacing = 2, MinWidth = 260, MaxWidth = 380 };
        var flyout = new Flyout { Content = new ScrollViewer { Content = list, MaxHeight = 420 } };
        list.Children.Add(new TextBlock { Text = $"📌 {Loc.T("ข้อความที่ปักหมุด")}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        foreach (var pin in ViewModel.Pins)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var open = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new TextBlock { Text = ViewModel.PinPreview(pin), TextWrapping = TextWrapping.Wrap, MaxLines = 2, FontSize = 13 },
            };
            open.Click += (_, _) =>
            {
                flyout.Hide();
                ViewModel.GoTo(pin);
            };
            var unpin = new Button { Content = Loc.T("เลิกปักหมุด"), FontSize = 12 };
            unpin.Click += (_, _) =>
            {
                flyout.Hide();
                ViewModel.Unpin(pin.Id);
            };
            Grid.SetColumn(unpin, 1);
            row.Children.Add(open);
            row.Children.Add(unpin);
            list.Children.Add(row);
        }
        flyout.ShowAt(PinsMore);
    }

    private async void OnAttach(object sender, RoutedEventArgs e)
    {
        var to = ViewModel.Target;
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        await UploadAll(files, to);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var to = ViewModel.Target;
        await UploadAll((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().ToList(), to);
    }

    private bool finishingRecording;

    private async void OnMic(object sender, RoutedEventArgs e)
    {
        if (finishingRecording)
        {
            MicButton.IsChecked = false;
            return;
        }
        if (!recorder.Recording)
        {
            try
            {
                recorder.Start();
                recordingFor = ViewModel.Target;
                MicButton.IsChecked = true;
                ShowRecording();
                recordingClock ??= new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                recordingClock.Tick -= OnRecordingTick;
                recordingClock.Tick += OnRecordingTick;
                recordingClock.Start();
                ToolTipService.SetToolTip(MicButton, "กำลังอัด… กดอีกครั้งเพื่อแนบเสียง");
            }
            catch (Exception problem)
            {
                MicButton.IsChecked = false;
                ViewModel.Error = $"อัดเสียงไม่ได้: {problem.Message} (ตรวจสิทธิ์ไมโครโฟนใน Settings → Privacy → Microphone)";
            }
            return;
        }
        await FinishRecording(send: true);
    }

    /// <summary>The person went away while recording: the microphone stops, and what was said waits unsent.</summary>
    internal void StopRecordingAndKeep()
    {
        if (recorder.Recording && !finishingRecording) _ = FinishRecording(send: false);
    }

    private async Task FinishRecording(bool send)
    {
        finishingRecording = true;
        MicButton.IsChecked = false;
        EndRecordingUi();
        ToolTipService.SetToolTip(MicButton, "อัดข้อความเสียง (กดอีกครั้งเพื่อส่ง)");
        var to = recordingFor; // the chat the recording was started in, whatever is open now
        byte[] wav;
        try
        {
            wav = await recorder.Stop();
        }
        catch (Exception problem)
        {
            ViewModel.Error = $"อัดเสียงไม่ได้: {problem.Message}";
            return;
        }
        finally
        {
            finishingRecording = false;
        }
        if (wav.Length <= 44) return;
        using var stream = new MemoryStream(wav);
        var here = await ViewModel.Attach(stream, $"voice-{DateTime.Now:yyyyMMdd-HHmmss}.wav", "audio/wav", to: to);
        // A voice message alone goes out at once, like the web's mic button — only from its own chat; one that
        // ended up elsewhere (or did not upload) waits, and nothing else is sent in its place.
        if (!here) return;
        if (!send) ViewModel.Info = Loc.T("หยุดอัดเสียงแล้ว — ไฟล์รออยู่ ยังไม่ได้ส่ง");
        else if (ViewModel.Draft.Trim().Length == 0) ViewModel.Send();
    }

    /// <summary>The web's recording bar (#rec-bar): that it is recording, for how long, and how to send or drop it.</summary>
    private void ShowRecording()
    {
        var seconds = (int)recorder.Elapsed.TotalSeconds;
        ViewModel.Info = $"🔴 กำลังอัดเสียง {seconds / 60}:{seconds % 60:00} · กดไมค์อีกครั้งเพื่อส่ง · Esc เพื่อยกเลิก";
    }

    private void OnRecordingTick(object? sender, object e)
    {
        if (recorder.Recording) ShowRecording();
        else EndRecordingUi();
    }

    private void EndRecordingUi()
    {
        recordingClock?.Stop();
        if (ViewModel.Info.StartsWith("🔴", StringComparison.Ordinal)) ViewModel.Info = "";
    }

    /// <summary>Esc while recording drops the take without sending it.</summary>
    private bool CancelRecording()
    {
        if (!recorder.Recording) return false;
        recorder.Cancel();
        MicButton.IsChecked = false;
        EndRecordingUi();
        return true;
    }
}
