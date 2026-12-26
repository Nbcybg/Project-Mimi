using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Audio;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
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
    public DataTemplate? Question { get; set; }
    public DataTemplate? Task { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        TaskItem => Task,
        MessageItem => Message,
        PendingItem => Pending,
        LiveItem => Live,
        NoteItem => Note,
        PermissionItem => Permission,
        QuestionItem => Question,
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
    public DataTemplate? Card { get; set; }
    public DataTemplate? Thinking { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        ThinkingRow => Thinking,
        ToolRow => Tool,
        FileItem => File,
        CardView => Card,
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
    private readonly ScrollFollow follow = new();
    /// <summary>A scroll to the end is already on its way: one per update is enough.</summary>
    private bool scrollQueued;
    /// <summary>An answer is being read aloud right now (the app posts the speaker's state here).</summary>
    private bool reading;

    /// <summary>The person asked to stop reading aloud (the menu, the button, or turning auto-read off).</summary>
    public event Action? StopReading;

    private readonly Controls.ModelList modelList;

    public ChatView(ChatViewModel viewModel, Func<nint> window)
    {
        ViewModel = viewModel;
        this.window = window;
        InitializeComponent();
        modelList = BuildModelList();
        modelList.Flyout.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top;
        ModelButton.Flyout = modelList.Flyout;
        SetUpComposer();
        // The words of the chat screen follow the app's language, also when it changes while the chat is open.
        void Words()
        {
            // Character/Rail are icon-only now: their names come from tr:Tr.Name in the XAML.
            Composer.PlaceholderText = Loc.T("chat.type_a_message");
            RefreshComposerHint();
            Meter();
            OlderNote.Text = Loc.T("chat.viewing_an_older_session");
            BackToLatestLink.Content = Loc.T("chat.back_to_the_latest_session");
            LoadOlderLink.Content = Loc.T("chat.load_earlier_messages");
            SessionsMenu.Placement = Controls.LayoutDirection.TrailingEdge;
            ChatMenu.Placement = Controls.LayoutDirection.TrailingEdge;
        }
        Words();
        Loc.Changed += () => DispatcherQueue.TryEnqueue(Words);
        viewModel.Grew += () => DispatcherQueue.TryEnqueue(ScrollDown);
        // Another conversation starts at its newest message; so does sending one.
        viewModel.Items.CollectionChanged += (_, args) =>
        {
            if (args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset) return;
            follow.Reset();
            UpdateJump();
        };
        viewModel.Sent += () => follow.Follow();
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
            if (ViewModel.Items.FirstOrDefault(item => item.Key == key) is not { } row) return;
            follow.Leave();
            Messages.UpdateLayout(); // a scroll to the end still on its way must not win over this one
            Messages.ScrollIntoView(row, ScrollIntoViewAlignment.Leading);
        });
    }

    public ChatViewModel ViewModel { get; }

    private static bool solo;
    private static bool showPrompt;
    private static double textSize = 14;

    public static HorizontalAlignment Side(bool user) => user ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    // app.css .user / .tx: 14px corners with a 4px tail on the speaker's side; padding 8px 13px / 8px 12px.
    // The character screen (.solo .tx / .user): round bubbles, 16px / 18px, padding 10px 14px / 9px 15px.
    public static CornerRadius BubbleRadius(bool user) => user ? new CornerRadius(22, 22, 6, 22) : new CornerRadius(6, 22, 22, 22);
    public static Thickness BubblePadding(bool user) => user ? new Thickness(16, 10, 16, 10) : new Thickness(16, 12, 16, 12);
    public static CornerRadius UserRadius() => BubbleRadius(true);
    public static CornerRadius AgentRadius() => BubbleRadius(false);
    public static Thickness UserPadding() => BubblePadding(true);
    public static Thickness AgentPadding() => BubblePadding(false);
    public static double ChatTextSize() => textSize;
    /// <summary>The send button exists only when there is something to send (web .box.empty #send).</summary>
    /// <summary>Send stays on the box (disabled while empty); only the busy Stop button takes its place.</summary>
    public static Visibility SendVisibility(bool canSend, bool busy) => busy && !canSend ? Visibility.Collapsed : Visibility.Visible;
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
        showPrompt || thinking || parts.Any(part => part is not ToolRow { IsChecklist: false }) ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Tool rows are part of "show prompt"; a to-do list shows either way.</summary>
    public static Visibility ToolRowVisibility(bool checklist) => showPrompt || checklist ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>A detail line (what an answer used) shows with "show prompt" only.</summary>
    public static Visibility NoteVisibility(bool detail) => showPrompt || !detail ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>
    /// A stored agent message whose only content is tool lines disappears whole when "แสดง prompt" is off
    /// (no empty bubble, no name, no time — the web leaves nothing visible behind either).
    /// </summary>
    public static Visibility MessageBlockVisibility(bool isUser, bool hasText, bool hasFiles, bool hasCards, bool hasApproval, bool hasQuote, bool hasForwarded) =>
        isUser || showPrompt || hasText || hasFiles || hasCards || hasApproval || hasQuote || hasForwarded ? Visibility.Visible : Visibility.Collapsed;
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
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static string MailConfirmHint() => Loc.T("chat.mail_confirm_every_time");
    /// <summary>Several pins: the list; one pin: unpin it.</summary>
    public static string PinsGlyph(bool many) => many ? "" : "";

    // The words of the rows' buttons (x:Bind in a template takes no literal argument, so one function each).
    public static string WordApprove() => Loc.T("chat.approve");
    public static string WordReject() => Loc.T("chat.reject");
    public static string WordAllowOnce() => Loc.T("common.allow_once");
    public static string WordAllowMore() => Loc.T("chat.allow");
    public static string WordForTask() => Loc.T("chat.for_this_task");
    public static string WordForSession() => Loc.T("chat.for_this_session");
    public static string WordAlways() => Loc.T("chat.always_allow");
    public static string WordDeny() => Loc.T("common.deny");
    // "หยุดชั่วคราว" is also a task's state ("paused"); the button is a verb, so it has its own English.
    public static string WordPause() => Loc.T("chat.pause");
    public static string WordResume() => Loc.T("chat.resume");
    public static string WordCancel() => Loc.T("common.cancel");
    public static string WordPutBack() => Loc.T("chat.put_files_back");
    public static string WordSendAgain() => Loc.T("chat.send_again");
    public static string WordBackToBox() => Loc.T("chat.back_to_box");
    public static string WordStop() => Loc.T("chat.stop");

    /// <summary>The thinking line was clicked: open or close the reasoning text.</summary>
    private void OnThinkingToggle(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ThinkingRow row) row.Toggle();
    }

    /// <summary>The Stop button beside the silence watch: the same action as the composer's.</summary>
    private void OnLiveStop(object sender, RoutedEventArgs e) => ViewModel.Stop();

    public void FocusComposer() => Composer.Focus(FocusState.Programmatic);

    /// <summary>Something is being read aloud: the stop button shows, and the message menu offers to stop it.</summary>
    public void SetReading(bool value)
    {
        reading = value;
        StopReadingButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnStopReading(object sender, RoutedEventArgs e) => StopReading?.Invoke();

    private void OnQueueToggle(object sender, RoutedEventArgs e)
    {
        ViewModel.CtrlEnterQueues = QueueToggle.IsChecked == true;
        RefreshComposerHint();
    }

    /// <summary>Something arrived: the list goes to the end only while the person is there (<see cref="ScrollFollow"/>).</summary>
    private void ScrollDown()
    {
        // A new chat's list has no scroller yet when the page loads: without another look here the chat would never follow its answers.
        HookMessagesScroll();
        follow.Saw(ViewModel.Items.OfType<MessageItem>().Where(message => !message.IsUser).Select(message => message.Id));
        // One scroll per update, once the list has measured the new words: no forced layout here. It goes to
        // the end of the list, never to the top of the last row: a tall streaming answer would scroll up.
        if (follow.Following && ViewModel.Items.Count > 0 && messagesScroll is not null && !scrollQueued)
        {
            scrollQueued = true;
            DispatcherQueue.TryEnqueue(() =>
            {
                scrollQueued = false;
                if (!follow.Following || messagesScroll is not { } scroll) return;
                follow.ScrollingTo(scroll.ScrollableHeight);
                scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
            });
        }
        UpdateJump();
        QueueBubbleFade();
    }

    private void UpdateJump()
    {
        var below = messagesScroll is { } scroll ? scroll.ScrollableHeight - scroll.VerticalOffset : 0;
        JumpButton.Visibility = !follow.Following && (below > ScrollFollow.Near || follow.Unseen > 0) ? Visibility.Visible : Visibility.Collapsed;
        JumpCount.Text = follow.Unseen.ToString();
        JumpCount.Visibility = follow.Unseen > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnJumpToLatest(object sender, RoutedEventArgs e)
    {
        follow.Follow();
        ScrollDown();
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
        // ระหว่าง AI กำลังตอบ: ปุ่มสลับกำหนดว่าปุ่มไหนแทรกและปุ่มไหนเข้าคิว (core ต่อคิวเอง)
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        ViewModel.Send(queued: ViewModel.CtrlEnterQueues ? ctrl : !ctrl);
    }

    private static T Tagged<T>(object sender) => (T)((FrameworkElement)sender).Tag;

    private void OnApprove(object sender, RoutedEventArgs e) => ViewModel.Approve(Tagged<MessageItem>(sender).Approval!.Id, true);
    private void OnReject(object sender, RoutedEventArgs e) => ViewModel.Approve(Tagged<MessageItem>(sender).Approval!.Id, false);
    private void OnQuestionCardLoaded(object sender, RoutedEventArgs e) =>
        ((QuestionCard)sender).Answer = (id, answers) => ViewModel.AnswerQuestion(id, answers);

    private void OnLoadOlderClick(object sender, RoutedEventArgs e) => LoadOlderKeepingPlace(() => ViewModel.LoadOlder());

    private void OnAllowOnce(object sender, RoutedEventArgs e) => AnswerPermission(sender, true, "once");
    private void OnAllowTask(object sender, RoutedEventArgs e) => AnswerPermission(sender, true, "task");
    private void OnAllowSession(object sender, RoutedEventArgs e) => AnswerPermission(sender, true, "session");
    private void OnAllowAlways(object sender, RoutedEventArgs e) => AnswerPermission(sender, true, "always");
    private void OnDeny(object sender, RoutedEventArgs e) => AnswerPermission(sender, false);
    private void OnUnstage(object sender, RoutedEventArgs e) => UnstageChip(Tagged<AttachmentView>(sender));

    // ---------- the permission card: its arrival, its pressed buttons and the answer it shows ----------

    /// <summary>The permission cards on screen, by request id: an answer animates the card it was given on.</summary>
    private readonly Dictionary<string, WeakReference<Border>> permissionCards = new();

    /// <summary>A card has come into view: it rises in, and its buttons get their pressed size.</summary>
    private void OnPermissionCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border card) return;
        Controls.Motion.PermissionIn(card);
        foreach (var button in Elements(card).OfType<Button>())
        {
            WirePress(button);
            // The task / session / always answers are menu items, made only when the menu opens.
            if (button is DropDownButton { Flyout: MenuFlyout menu })
            {
                menu.Opening -= OnAllowMenuOpening;
                menu.Opening += OnAllowMenuOpening;
            }
        }
        if (card.DataContext is not PermissionItem item) return;
        // A recycled card may still be filed under the request it showed before.
        foreach (var key in permissionCards.Where(pair => pair.Value.TryGetTarget(out var other) && ReferenceEquals(other, card)).Select(pair => pair.Key).ToList())
            permissionCards.Remove(key);
        permissionCards[item.Request.Id] = new WeakReference<Border>(card);
    }

    /// <summary>The answers inside the "Allow…" menu are pressed like the card's buttons.</summary>
    private void OnAllowMenuOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu) return;
        foreach (var entry in menu.Items.OfType<MenuFlyoutItem>()) WirePress(entry);
    }

    /// <summary>A button of an answer scales while it is pressed (set once per element, never twice).</summary>
    private void WirePress(FrameworkElement target)
    {
        target.PointerPressed -= OnPressDown;
        target.PointerPressed += OnPressDown;
        target.PointerReleased -= OnPressUp;
        target.PointerReleased += OnPressUp;
        target.PointerCanceled -= OnPressUp;
        target.PointerCanceled += OnPressUp;
        target.PointerExited -= OnPressUp;
        target.PointerExited += OnPressUp;
        target.PointerCaptureLost -= OnPressUp;
        target.PointerCaptureLost += OnPressUp;
    }

    private static void OnPressDown(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement target) Controls.Motion.Press(target, true);
    }

    private static void OnPressUp(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement target) Controls.Motion.Press(target, false);
    }

    /// <summary>
    /// The list reuses a card for another request: it must show that request's buttons again, not the
    /// answer of the one before (else the new request could not be answered).
    /// </summary>
    private void OnPermissionCardDataChanged(FrameworkElement sender, DataContextChangedEventArgs e)
    {
        if (sender is not Border card) return;
        if (FindTagged(card, "permission-buttons") is { } buttons)
        {
            buttons.IsHitTestVisible = true;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(buttons);
            visual.StopAnimation("Opacity");
            visual.Opacity = 1;
        }
        if (FindTagged(card, "permission-result") is { } result) result.Visibility = Visibility.Collapsed;
        if (e.NewValue is not PermissionItem item) return;
        foreach (var key in permissionCards.Where(pair => pair.Value.TryGetTarget(out var other) && ReferenceEquals(other, card)).Select(pair => pair.Key).ToList())
            permissionCards.Remove(key);
        permissionCards[item.Request.Id] = new WeakReference<Border>(card);
    }

    /// <summary>
    /// The answer goes to the core at once; then the card shows what was chosen (a check or cross and one
    /// line) while its buttons fade, so the person sees it before the row goes. Nothing here delays the reply.
    /// </summary>
    private void AnswerPermission(object sender, bool allow, string scope = "once")
    {
        if (sender is not FrameworkElement { Tag: PermissionItem item }) return;
        ViewModel.Answer(item.Request.Id, allow, scope);
        if (!Controls.Motion.Micro) return;
        if (!permissionCards.TryGetValue(item.Request.Id, out var known) || !known.TryGetTarget(out var card) || !Equals(card.DataContext, item)) return;
        ShowPermissionResult(card, allow, scope);
    }

    /// <summary>The answered card: its buttons leave and its one-line result pops in.</summary>
    private static void ShowPermissionResult(Border card, bool allow, string scope)
    {
        if (FindTagged(card, "permission-buttons") is { } buttons)
        {
            // No second answer while the card waits to go.
            buttons.IsHitTestVisible = false;
            Controls.Motion.FadeOut(buttons);
        }
        if (FindTagged(card, "permission-result") is not { } result) return;
        if (FindTagged(card, "permission-result-icon") is FontIcon icon)
        {
            icon.Glyph = allow ? "\uE73E" : "\uE711";
            icon.Foreground = (Brush)Application.Current.Resources[allow ? "MimiOkBrush" : "MimiBadBrush"];
        }
        if (FindTagged(card, "permission-result-text") is TextBlock text) text.Text = PermissionResultText(allow, scope);
        result.Visibility = Visibility.Visible;
        if (FindTagged(card, "permission-result-icon") is FrameworkElement pop) Controls.Motion.PopIn(pop);
        if (FindTagged(card, "permission-result-text") is FrameworkElement line) Controls.Motion.FadeIn(line);
    }

    private static string PermissionResultText(bool allow, string scope) =>
        !allow ? Loc.T("chat.permission_denied")
        : scope == "task" ? Loc.T("chat.permission_allowed_task")
        : scope == "session" ? Loc.T("chat.permission_allowed_session")
        : scope == "always" ? Loc.T("chat.permission_allowed_always")
        : Loc.T("chat.permission_allowed_once");

    /// <summary>Every element under a node, itself included.</summary>
    private static IEnumerable<FrameworkElement> Elements(DependencyObject root)
    {
        if (root is FrameworkElement element) yield return element;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Elements(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static FrameworkElement? FindTagged(DependencyObject root, string tag) =>
        Elements(root).FirstOrDefault(element => element.Tag as string == tag);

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

    // ---------- the server's turn queue ----------

    public static string WordQueueList() => Loc.T("chat.queue");
    public static string WordQueuePause() => Loc.T("chat.hold_queue");

    private void OnQueuePause(object sender, RoutedEventArgs e) => ViewModel.PauseQueue();

    private void OnQueueResume(object sender, RoutedEventArgs e) => _ = ResumeQueued(null, ViewModel.QueueResendsShown);

    private async Task ResumeQueued(long? id, bool resendsShown)
    {
        var chat = ViewModel.ChatId;
        if (resendsShown)
        {
            var ask = new ContentDialog
            {
                FlowDirection = Controls.LayoutDirection.Flow,
                XamlRoot = XamlRoot,
                Content = new TextBlock { Text = Loc.T("chat.some_of_these_already_show_in"), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = Loc.T("chat.resume"),
                CloseButtonText = Loc.T("common.cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            try
            {
                if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return; // another dialog is open: nothing is resumed
            }
        }
        // The answer is for the chat that was asked about.
        if (ViewModel.ChatId == chat) ViewModel.ResumeQueue(id);
    }

    private void OnQueueList(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var item in ViewModel.QueuedMessages)
        {
            var entry = new MenuFlyoutSubItem { Text = $"{item.StatusLabel}: {item.Preview}" };
            if (item.Stopped) entry.Items.Add(Item(Loc.T("chat.resume"), () => _ = ResumeQueued(item.Id, item.Sent)));
            entry.Items.Add(Item(Loc.T(item.Status == "running" ? "chat.stop_and_drop" : "chat.drop"), () => ViewModel.CancelQueued(item.Id)));
            menu.Items.Add(entry);
        }
        if (menu.Items.Count > 0) menu.ShowAt((FrameworkElement)sender);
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
        FillSessions(SessionsMenu.Items);
    }

    /// <summary>
    /// The sessions of this chat: new, pin, chapter, rename, fork, nest, archive and the list. The header's menu and the
    /// character screen's ⋯ menu both build from here — the character screen has no header, and used to lose all of it.
    /// </summary>
    private void FillSessions(IList<MenuFlyoutItemBase> items)
    {
        items.Add(Item(Loc.T("chat.new_session_2"), ViewModel.NewSession));
        var current = ViewModel.CurrentSession;
        if (current is not null)
        {
            items.Add(new MenuFlyoutSeparator());
            var pin = new ToggleMenuFlyoutItem { Text = Loc.T(current.Pinned ? "chat.session_unpin" : "chat.session_pin"), IsChecked = current.Pinned };
            pin.Click += (_, _) => ViewModel.PinSession(!current.Pinned);
            items.Add(pin);
            var chapter = new ToggleMenuFlyoutItem { Text = Loc.T(current.IsChapter ? "chat.session_unchapter" : "chat.session_chapter"), IsChecked = current.IsChapter };
            chapter.Click += (_, _) => ViewModel.ChapterSession(!current.IsChapter);
            items.Add(chapter);
            items.Add(Item(Loc.T("chat.session_mark_unread"), ViewModel.MarkSessionUnread));
            items.Add(Item(Loc.T("chat.session_rename"), () => _ = RenameSession()));
            items.Add(Item(Loc.T("chat.session_fork"), () => ViewModel.ForkSession()));
            // A side room's parent is fixed by the core: it cannot be nested or moved.
            if (!current.Side)
            {
                var nest = new MenuFlyoutSubItem { Text = Loc.T("chat.session_nest") };
                nest.Items.Add(Item(Loc.T("chat.session_root"), () => ViewModel.NestSession(null)));
                foreach (var (id, label, _, _, _, _, side) in ViewModel.SessionChoices.Where(choice => choice.Id != current.Id && !choice.Side).Take(20))
                    nest.Items.Add(Item(label, () => ViewModel.NestSession(id)));
                items.Add(nest);
            }
            items.Add(Item(Loc.T(current.Archived ? "chat.session_unarchive" : "chat.session_archive"), () => ViewModel.ArchiveSession(!current.Archived)));
        }
        if (ViewModel.SessionChoices.Count > 0) items.Add(new MenuFlyoutSeparator());
        foreach (var (id, label, selected, _, _, _, _) in ViewModel.SessionChoices.Take(40))
        {
            var entry = new ToggleMenuFlyoutItem { Text = label, IsChecked = selected };
            entry.Click += (_, _) => ViewModel.OpenSession(id);
            items.Add(entry);
        }
    }

    /// <summary>The ⋯ of the character screen: the sessions, and the chat's own menu under "chat options".</summary>
    private void OnSoloMenuOpening(object sender, object e)
    {
        SoloMenu.Items.Clear();
        FillSessions(SoloMenu.Items);
        SoloMenu.Items.Add(new MenuFlyoutSeparator());
        var chat = new MenuFlyoutSubItem { Text = Loc.T("chat.chat_options") };
        FillChat(chat.Items);
        SoloMenu.Items.Add(chat);
        if (ViewModel.CanPickModel)
        {
            var model = new MenuFlyoutItem { Text = Loc.T("chat.model_for_this_chat") + " …" };
            // The list opens once the menu has closed, from the same button.
            model.Click += (_, _) => DispatcherQueue.TryEnqueue(() => modelList.Flyout.ShowAt(SoloMore));
            SoloMenu.Items.Add(model);
        }
    }

    /// <summary>The model this chat answers with: each agent's own, or one preset / model for all of them.</summary>
    private Controls.ModelList BuildModelList() => new(new Controls.ModelListOptions
    {
        Lookups = () => App.Instance?.ConnectorLookups,
        Current = () => ViewModel.ModelOverride,
        Pick = reference =>
        {
            ViewModel.PickModel(reference);
            Meter();
        },
        Prefix = "Chat",
        Empty = Loc.T("chat.model_agents_own"),
        Capability = "model",
    });

    private async Task RenameSession()
    {
        if (ViewModel.CurrentSession is not { } session) return;
        var title = new TextBox { Header = Loc.T("chat.session_rename"), Text = session.Title, MaxLength = 120 };
        var dialog = new ContentDialog
        {
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            Title = Loc.T("chat.session_rename"),
            Content = title,
            PrimaryButtonText = Loc.T("common.save"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && title.Text.Trim().Length > 0)
            ViewModel.RenameSession(title.Text.Trim());
    }

    /// <summary>The plug in the header: which connectors exist and which ones are connected (Hub/Lookups).</summary>
    private void OnConnectorMenuOpening(object sender, object e)
    {
        ConnectorMenu.Items.Clear();
        var lookups = App.Instance?.ConnectorLookups;
        var connectors = lookups?.Get("connectors") ?? [];
        if (connectors.Count == 0)
        {
            ConnectorMenu.Items.Add(new MenuFlyoutItem { Text = Loc.T("chat.no_connectors_here"), IsEnabled = false });
            return;
        }
        foreach (var (id, label) in connectors.Take(30))
        {
            var connected = lookups!.Items("connections").Any(entry => entry.S("connector") == id && entry.B("connected"));
            ConnectorMenu.Items.Add(Item($"{label} — {(connected ? Loc.T("common.connected") : Loc.T("manage.not_connected"))}",
                () => App.Instance?.ShowHub("accounts")));
        }
    }

    /// <summary>The chat's menu: read aloud by itself, rename / members, download as CSV, delete.</summary>
    private void OnChatMenuOpening(object sender, object e)
    {
        ChatMenu.Items.Clear();
        FillChat(ChatMenu.Items);
    }

    private void FillChat(IList<MenuFlyoutItemBase> items)
    {
        var speak = new ToggleMenuFlyoutItem { Text = Loc.T("chat.read_new_answers_aloud"), IsChecked = ViewModel.AutoSpeak };
        speak.Click += (_, _) =>
        {
            ViewModel.AutoSpeak = speak.IsChecked;
            // Turning it off also ends what is being read now.
            if (!speak.IsChecked) StopReading?.Invoke();
        };
        items.Add(speak);
        items.Add(Item(Loc.T(ViewModel.Chat?.Kind == "group" ? "chat.rename_and_members" : "chat.rename_chat"), () => _ = EditChat()));
        items.Add(Item(Loc.T("chat.download_this_chat_csv"), () => _ = App.Instance?.Download($"/api/export/chat/{ViewModel.ChatId}.csv", $"mimi-chat-{ViewModel.ChatId}.csv")));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Item(Loc.T("chat.delete_this_chat"), () => _ = DeleteChat()));
    }

    private async Task EditChat()
    {
        if (ViewModel.Chat is not { } chat) return;
        var title = new TextBox { Header = Loc.T("chat.chat_name_empty_member_names"), Text = chat.Title };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(title);
        var boxes = new List<(CheckBox Box, string Name)>();
        if (chat.Kind == "group")
        {
            content.Children.Add(new TextBlock { Text = Loc.T("chat.members_the_first_answers_when_nobody"), FontSize = 12 });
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
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            Title = chat.Kind == "group" ? Loc.T("chat.edit_group_2") : Loc.T("chat.rename_chat_2"),
            Content = new ScrollViewer { Content = content, MaxHeight = 480 },
            PrimaryButtonText = Loc.T("common.save"),
            CloseButtonText = Loc.T("common.cancel"),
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
            ViewModel.Error = Loc.T("chat.a_group_needs_at_least_2");
            return;
        }
        ViewModel.UpdateChat(title.Text.Trim(), chat.Kind == "group" ? chosen : null);
    }

    private async Task DeleteChat()
    {
        var dialog = new ContentDialog
        {
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            Title = Loc.T("chat.delete_this_chat_2"),
            Content = new TextBlock { Text = Loc.T("chat.all_messages_and_sessions_of_this"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.T("common.delete"),
            CloseButtonText = Loc.T("common.cancel"),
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
        var menu = MessageMenu(message, SelectedText(args.OriginalSource as DependencyObject, sender));
        if (args.TryGetPosition(sender, out var point)) menu.ShowAt(sender, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt((FrameworkElement)sender);
    }

    /// <summary>Right-clicking highlighted message text offers "copy selection" before the message actions.</summary>
    private static string SelectedText(DependencyObject? source, DependencyObject bubble)
    {
        for (var node = source; node is not null && node != bubble; node = VisualTreeHelper.GetParent(node))
            if (node is Controls.MessageText text && text.SelectedText.Length > 0) return text.SelectedText;
        return "";
    }

    private void OnMessageMore(object sender, RoutedEventArgs e) => MessageMenu(Tagged<MessageItem>(sender)).ShowAt((FrameworkElement)sender);

    /// <summary>A tap/click on the bubble opens the same actions as the ⋯ button (web's touch .sel bar).</summary>
    private void OnMessageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MessageItem message }) return;
        if (e.OriginalSource is Microsoft.UI.Xaml.Documents.Hyperlink) return;
        // A file's button or a player inside the bubble has its own job.
        for (var node = e.OriginalSource as DependencyObject; node is not null && !ReferenceEquals(node, sender); node = VisualTreeHelper.GetParent(node))
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or MediaPlayerElement) return;
        MessageMenu(message).ShowAt((FrameworkElement)sender);
    }

    private void OnQuoteTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MessageItem { QuoteId: { } original } }) return;
        e.Handled = true;
        ViewModel.GoToMessage(original);
    }

    /// <summary>Unfolds the tool's name and raw input under a permission question.</summary>
    private void OnRawDetails(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Parent: StackPanel { Children: [_, TextBlock raw] } }) raw.Visibility = raw.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnTryAgain(object sender, RoutedEventArgs e) => _ = AskAnswerAgain();

    private void OnSendAgain(object sender, RoutedEventArgs e) => ViewModel.RetryPending(Tagged<PendingItem>(sender).ClientId);

    private void OnBackToBox(object sender, RoutedEventArgs e)
    {
        ViewModel.DiscardPending(Tagged<PendingItem>(sender).ClientId);
        FocusComposer();
    }

    private void OnAnswerAgain(object sender, RoutedEventArgs e) => _ = AskAnswerAgain();

    private async Task AskAnswerAgain()
    {
        var chat = ViewModel.ChatId;
        var dialog = new ContentDialog
        {
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            Title = Loc.T("chat.answer_again_title"),
            Content = new TextBlock { Text = Loc.T("chat.answer_again_explained"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.T("chat.answer_again"),
            CloseButtonText = Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return; // another dialog is open
        }
        if (ViewModel.ChatId == chat) ViewModel.Regenerate();
    }

    private MenuFlyout MessageMenu(MessageItem message, string selected = "")
    {
        var menu = new MenuFlyout();
        FillMessageMenu(menu, message, selected);
        return menu;
    }

    /// <summary>
    /// The message text is selectable, and a selectable text block answers a right-click itself (App.xaml's text menu) —
    /// the bubble's own ContextRequested never saw it. So the text blocks of a message carry this menu as their flyout.
    /// </summary>
    private void OnMessageTextLoaded(object sender, RoutedEventArgs e)
    {
        var text = (Controls.MessageText)sender;
        text.FillMenu = (menu, selected) =>
        {
            for (DependencyObject? node = text; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is FrameworkElement { Tag: MessageItem message })
                {
                    FillMessageMenu(menu, message, selected);
                    return;
                }
            }
        };
    }

    private void FillMessageMenu(MenuFlyout menu, MessageItem message, string selected)
    {
        MenuFlyoutItem Item(string text, Action act, string? glyph = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
            item.Click += (_, _) => act();
            return item;
        }
        if (selected.Length > 0)
        {
            menu.Items.Add(Item(Loc.T("chat.copy_selection"), () => Copy(selected), "\uE8C8"));
            menu.Items.Add(Item(Loc.T("chat.quote_selection"), () => Quote(selected), "\uE9B1"));
            menu.Items.Add(Item(Loc.T("chat.attach_selection"), () => _ = ViewModel.Attach(
                new MemoryStream(Encoding.UTF8.GetBytes(selected)), "selection.txt", "text/plain", Loc.T("chat.attach_selection")), "\uE723"));
        }
        menu.Items.Add(Item(Loc.T(message.Loved ? "chat.unlike" : "chat.like"), () => ViewModel.React(message.Id, ChatViewModel.Love), message.Loved ? "\uEB52" : "\uEB51"));
        var react = new MenuFlyoutSubItem { Text = Loc.T("chat.react"), Icon = new FontIcon { Glyph = "\uE76E" } };
        foreach (var emoji in ChatViewModel.QuickReactions)
        {
            react.Items.Add(Item(message.ReactionList.Contains(emoji) ? $"{emoji}  ({Loc.T("chat.remove")})" : emoji, () => ViewModel.React(message.Id, emoji)));
        }
        menu.Items.Add(react);
        menu.Items.Add(Item(Loc.T("chat.reply"), () =>
        {
            ViewModel.ReplyTo(message.Id);
            FocusComposer();
        }, "\uE97A"));
        var forward = new MenuFlyoutSubItem { Text = Loc.T("chat.forward"), Icon = new FontIcon { Glyph = "\uE89C" } };
        foreach (var (id, title) in ViewModel.ForwardTargets) forward.Items.Add(Item(title, () => ViewModel.Forward(message.Id, id)));
        if (forward.Items.Count == 0) forward.Items.Add(new MenuFlyoutItem { Text = Loc.T("chat.no_other_chat_to_forward_to"), IsEnabled = false });
        menu.Items.Add(forward);
        if (message.HasText) menu.Items.Add(Item(Loc.T("chat.copy_text"), () => Copy(MessageClipboard.PlainText(ViewModel.TextOf(message.Id))), "\uE8C8"));
        // An answer written in markdown can also go as it was written (the plain copy above loses the markup).
        if (!message.IsUser && message.HasText && MessageClipboard.HasMarkdown(message.Text))
            menu.Items.Add(Item(Loc.T("chat.copy_markdown"), () => Copy(ViewModel.TextOf(message.Id)), "\uE8C8"));
        if (!message.IsUser && message.HasText) menu.Items.Add(reading
            ? Item(Loc.T("chat.stop_reading"), () => StopReading?.Invoke(), "\uE71A")
            : Item(Loc.T("chat.read_aloud"), () => ViewModel.Speak(message.Id), "\uE767"));
        if (message.CanRegenerate) menu.Items.Add(Item(Loc.T("chat.answer_again"), () => _ = AskAnswerAgain(), Controls.Ui.GlyphRefresh));
        menu.Items.Add(Item(Loc.T(message.Pinned ? "chat.unpin" : "chat.pin"), () => ViewModel.TogglePin(message.Id), message.Pinned ? "\uE77A" : "\uE718"));
        menu.Items.Add(Item(Loc.T("chat.fork_from_here"), () => ViewModel.ForkSession(message.Id), "\uE8EE"));
        if (message.IsUser)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(Loc.T("chat.rewind_and_edit"), () => _ = AskRewind(message.Id), "\uE7A7"));
        }
    }

    private void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ViewModel.Error = Loc.T("chat.could_not_copy");
            return; // another program holds the clipboard
        }
        ViewModel.Info = Loc.T("chat.copied");
    }

    /// <summary>Puts the highlighted words in the composer as a quote, without losing what was typed.</summary>
    private void Quote(string text)
    {
        var quoted = string.Join("\n", text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(line => $"> {line}"));
        var at = Composer.SelectionStart;
        var before = at > 0 && Composer.Text[at - 1] != '\n' ? "\n" : "";
        var insert = $"{before}{quoted}\n";
        Composer.Text = Composer.Text.Insert(at, insert);
        Composer.SelectionStart = at + insert.Length;
        Composer.Focus(FocusState.Programmatic);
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
            FlowDirection = Controls.LayoutDirection.Flow,
            XamlRoot = XamlRoot,
            Title = Loc.T("chat.rewind_to_before_this_message"),
            Content = new TextBlock
            {
                Text = Loc.T("chat.this_message_and_everything_after_it"),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Loc.T("chat.rewind"),
            CloseButtonText = Loc.T("common.cancel"),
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
        list.Children.Add(new TextBlock { Text = Loc.T("chat.pinned_messages"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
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
            var unpin = new Button { Content = Loc.T("chat.unpin"), FontSize = 12 };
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

    private void OnAttachMenuOpening(object sender, object e)
    {
        AttachMenu.Items.Clear();
        AttachMenu.Items.Add(Item(Loc.T("chat.attach_files"), () => _ = AttachFiles()));
        AttachMenu.Items.Add(Item(Loc.T("chat.attach_folder"), () => _ = AttachFolder()));
    }

    private async Task AttachFolder()
    {
        var to = ViewModel.Target;
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        picker.FileTypeFilter.Add("*");
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        try
        {
            var root = folder.Path;
            var found = await Task.Run(() => FolderFiles.Under(root));
            var (take, more) = FolderFiles.Pick(found, ViewModel.Staged.Count);
            if (take.Count == 0 && !more)
            {
                ViewModel.Info = Loc.T("chat.folder_empty");
                return;
            }
            var files = new List<StorageFile>();
            foreach (var path in take) files.Add(await StorageFile.GetFileFromPathAsync(Path.Combine(root, path)));
            await UploadAll(files, to);
            if (more && ViewModel.ChatId == to.ChatId) ViewModel.Info = Loc.T("chat.folder_more", ("count", take.Count), ("max", FolderFiles.PerMessage));
        }
        catch (Exception error)
        {
            ViewModel.Error = Loc.T("app.could_not_open", ("name", folder.Name), ("message", error.Message));
        }
    }

    private async Task AttachFiles()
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
                ToolTipService.SetToolTip(MicButton, Loc.T("chat.recording_press_again_to_attach_the"));
            }
            catch (Exception problem)
            {
                MicButton.IsChecked = false;
                ViewModel.Error = Loc.T("chat.cannot_record_check_microphone_access_in", ("message", problem.Message));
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
        ToolTipService.SetToolTip(MicButton, Loc.T("chat.record_a_voice_message_press_again"));
        var to = recordingFor; // the chat the recording was started in, whatever is open now
        byte[] wav;
        try
        {
            wav = await recorder.Stop();
        }
        catch (Exception problem)
        {
            ViewModel.Error = Loc.T("chat.cannot_record", ("message", problem.Message));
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
        if (!send) ViewModel.Info = Loc.T("chat.recording_stopped_the_file_is_waiting");
        else if (ViewModel.Draft.Trim().Length == 0) ViewModel.Send();
    }

    /// <summary>The web's recording bar (#rec-bar): that it is recording, for how long, and how to send or drop it.</summary>
    private void ShowRecording()
    {
        var seconds = (int)recorder.Elapsed.TotalSeconds;
        ViewModel.Info = Loc.T("chat.recording_press_the_mic_again_to", ("minutes", seconds / 60), ("seconds", $"{seconds % 60:00}"));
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
