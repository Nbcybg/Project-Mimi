using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;
using Mimi.Core.ViewModels;
using Color = Windows.UI.Color;

namespace Mimi.App.Views;

/// <summary>
/// The chat's stage and its own look (the web's "Chat setting": ข้อมูล / หน้าตา): text size, theme, the
/// character and how much chat shows over it, where it stands, and the chat's background.
/// </summary>
public sealed partial class ChatView
{
    private App? app;
    private StageData? stage;
    private StageView? stageView;
    private SceneOverlay? scene;
    private string? mood;
    private Action<bool>? railPeek;
    private Action? railRepaint;
    private ScrollViewer? messagesScroll;
    private double keepFromBottom = -1;
    private int keepTries;
    private bool bubbleFadeQueued;
    private FadeMask? fadeMask;
    private bool maskFailed;
    private Border? stageFade;
    private readonly Dictionary<string, TextBox> statusBoxes = [];

    private static readonly (string Key, TextKey Label)[] StatusKeys = [("location", Loc.Key("chat.location")), ("outfit", Loc.Key("chat.outfit")), ("current_task", Loc.Key("chat.doing")), ("mood", Loc.Key("chat.mood"))];

    internal void Attach(App owner, StageData data, string cache)
    {
        app = owner;
        stage = data;
        stageView = new StageView(owner.Images, () => owner.Session.Api, cache);
        StageHost.Children.Add(stageView);
        stageView.Changed += PaintChatBrushes;
        // The web's .solo .stage .fade: a gradient over the lower 62% of the stage, so the chat
        // does not fight the character's face — transparent at its top, 60% of the stage colour at the bottom.
        stageFade = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = FadeBrush(),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        StageHost.Children.Add(stageFade);
        StageHost.SizeChanged += (_, _) => stageFade.Height = StageHost.ActualHeight * 0.62;
        // The situation picture lies over the messages (feature-gallery.js #cg), in the same row as the stage.
        scene = new SceneOverlay(owner.Images, owner.Config, () => owner.SaveConfig(later: true));
        if (StageHost.Parent is Grid layout)
        {
            Grid.SetRow(scene, Grid.GetRow(StageHost));
            Grid.SetRowSpan(scene, Grid.GetRowSpan(StageHost));
            // Under the messages, as #cg is in the web's stage (it used to be added last, above the chat).
            layout.Children.Insert(layout.Children.IndexOf(StageHost) + 1, scene);
        }
        data.Changed += () => DispatcherQueue.TryEnqueue(RefreshStage);
        StartRuleTimer();
        Messages.Loaded += (_, _) =>
        {
            HookMessagesScroll();
            // The list is there now: a chat that opened before it still goes to its newest message.
            ScrollDown();
        };
        Messages.ContainerContentChanging += (_, _) => QueueBubbleFade();
        Messages.SizeChanged += (_, _) => QueueBubbleFade();
        BottomDock.SizeChanged += (_, _) => UpdateSoloPadding();
        ViewModel.Grew += () => DispatcherQueue.TryEnqueue(OnGrew);
        ViewModel.PropertyChanged += (_, e) =>
        {
            // The chat's kind and agent arrive with chat-open: the character screen follows.
            if (e.PropertyName == nameof(ChatViewModel.ChatId)) DispatcherQueue.TryEnqueue(ApplyLook);
            if (e.PropertyName is nameof(ChatViewModel.ContextLabel) or nameof(ChatViewModel.ModelOverride)) Meter();
        };
        Theme.Changed += PaintChatBrushes;
        Theme.Changed += () => { if (stageFade is not null) stageFade.Background = FadeBrush(); };
    }

    /// <summary>The window can actually be seen (WP4): the stage stops its breath and the 3D view pauses.</summary>
    internal void SetStageShowing(bool showing) => stageView?.SetShowing(showing);

    private ChatLook Look => app is not null && ViewModel.ChatId != 0 ? app.Config.Look(ViewModel.ChatId) : new ChatLook();

    private ChatLook EditLook()
    {
        var look = app!.Config.Look(ViewModel.ChatId, create: true);
        return look;
    }

    /// <summary>The direct chat's agent, or null in a group.</summary>
    private string? DirectAgent() => ViewModel.Chat is { Kind: "direct" } chat && chat.AgentNames.Count > 0 ? chat.AgentNames[0] : null;

    private bool CharacterOn => Look.Character ?? app?.Config.Character ?? true;

    /// <summary>The look of the open chat (or the app's where the chat has none).</summary>
    internal void ApplyLook()
    {
        if (app is null) return;
        var look = Look;
        var size = look.TextSize ?? app.Config.TextSize;
        var pixels = size switch { 0 => 13, 2 => 17, _ => 14 };
        var textChanged = Math.Abs(textSize - pixels) > 0.01;
        var promptChanged = showPrompt != app.Config.ShowPrompt;
        textSize = pixels;
        showPrompt = app.Config.ShowPrompt;
        Messages.FontSize = pixels;
        CharacterButton.IsChecked = CharacterOn;
        CharacterButton.Visibility = DirectAgent() is null ? Visibility.Collapsed : Visibility.Visible;
        // How much of the chat shows over the character: none, the newest two, all. The view model
        // really filters the rows (the web's data-bubbles) — never a crop of the list.
        var level = CharacterOn && DirectAgent() is not null ? look.Bubbles ?? 2 : 2;
        ViewModel.BubbleLevel = level;
        Messages.Visibility = Visibility.Visible;
        // A direct chat with its character is the web's .solo screen: the stage is the page.
        ApplySolo(DirectAgent() is not null && CharacterOn);
        PaintChatBrushes();
        if (textChanged || promptChanged) RefreshRows();
        Meter();
        mood = null;
        for (var i = ViewModel.Items.Count - 1; i >= 0 && mood is null; i--)
        {
            if (ViewModel.Items[i] is MessageItem { IsUser: false } message) mood = StageData.LastEmojiKey(message.Text);
        }
        RefreshStage();
    }

    /// <summary>
    /// The web's character screen (.solo, html[data-mode="mobile"] .solo): the stage runs behind a floating
    /// composer and two glass buttons, and the chat is only the newest messages over the character.
    /// </summary>
    private void ApplySolo(bool on)
    {
        if (solo == on) return;
        solo = on;
        ChatHeader.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        SoloBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRowSpan(StageHost, on ? 3 : 1);
        Grid.SetRowSpan(MessagesHost, on ? 3 : 1);
        Grid.SetRowSpan(MessagesMask, on ? 3 : 1);
        if (scene is not null) Grid.SetRowSpan(scene, on ? 3 : 1);
        // The character screen floats the status/composer dock over the stage (the web's mobile .solo),
        // so the character fills the window and the messages reserve only the dock's real height.
        Grid.SetRow(BottomDock, on ? 0 : 2);
        Grid.SetRowSpan(BottomDock, on ? 4 : 2);
        BottomDock.VerticalAlignment = on ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        Messages.Padding = on ? new Thickness(10, 62, 10, 122) : new Thickness(10, 6, 10, 6);
        UpdateSoloPadding();
        ComposerArea.Padding = on ? new Thickness(10, 0, 10, 12) : new Thickness(10, 4, 10, 8);
        // The web's mobile composer: two glass circles, a glass input pill and send, not one box around all.
        ComposerBox.Background = on ? null : Theme.Brush("Panel");
        ComposerBox.BorderBrush = Theme.Brush("Line");
        ComposerBox.BorderThickness = new Thickness(on ? 0 : 1);
        ComposerBox.Padding = on ? new Thickness(0) : new Thickness(8, 7, 8, 7);
        ComposerBox.CornerRadius = new CornerRadius(on ? 0 : 28);
        Composer.Background = on ? Theme.Brush("SoloInput") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Composer.CornerRadius = new CornerRadius(on ? 24 : 0);
        Composer.Padding = on ? new Thickness(20, 13, 58, 13) : new Thickness(8, 6, 8, 6);
        Composer.MinHeight = on ? 48 : 0;
        // The send button sits inside the input's right end (web: margin 0 4px 4px -52px).
        if (SendHost.Parent is Grid line) line.ColumnSpacing = on ? 8 : 2;
        Grid.SetColumn(SendHost, on ? 2 : 4);
        SendHost.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        SendHost.Margin = on ? new Thickness(0, 0, 4, 4) : new Thickness(0);
        ComposerHint.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        EmojiButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new Control[] { AttachButton, MicButton })
        {
            button.Width = on ? 48 : 38;
            button.Height = on ? 48 : 38;
            button.CornerRadius = new CornerRadius(on ? 24 : 19);
            button.BorderThickness = new Thickness(on ? 1 : 0);
            button.Background = on ? Theme.Brush("GlassButton") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.BorderBrush = on ? Theme.Brush("GlassButtonLine") : null;
        }
        AttachButton.Foreground = Theme.Brush(on ? "GlassInk" : "Muted");
        MicButton.Foreground = Theme.Brush(on ? "GlassInk" : "Ink");
        foreach (var button in new Control[] { SendButton, StopButton })
        {
            button.Width = 40;
            button.Height = 40;
            button.CornerRadius = new CornerRadius(20);
            button.Padding = new Thickness(0);
        }
        if (stageView is not null) stageView.Solo = on;
        if (stageFade is not null)
        {
            stageFade.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) stageFade.Height = StageHost.ActualHeight * 0.62;
        }
        // The web's .solo .log.fade-top fades the bubbles themselves, not a black panel over them.
        ApplyMessageMask();
        QueueBubbleFade();
        PaintChatBrushes();
        // The name row and the brushes in the realised rows: a fresh pass of the item templates.
        RefreshRows();
        app?.ChatSoloChanged(on);
    }

    private void RefreshRows()
    {
        var items = Messages.ItemsSource;
        Messages.ItemsSource = null;
        Messages.ItemsSource = items;
        DispatcherQueue.TryEnqueue(() =>
        {
            follow.Follow();
            ScrollDown();
        });
        QueueBubbleFade();
    }

    private void HookMessagesScroll()
    {
        if (messagesScroll is not null) return;
        messagesScroll = FindDescendant<ScrollViewer>(Messages);
        if (messagesScroll is null) return;
        var scroll = messagesScroll;
        scroll.ViewChanged += (_, _) =>
        {
            follow.Moved(scroll.VerticalOffset, scroll.ScrollableHeight);
            if (!follow.Following && scroll.VerticalOffset < 80) LoadOlderKeepingPlace(() => ViewModel.LoadOlderByScroll());
            UpdateJump();
            QueueBubbleFade();
        };
        QueueBubbleFade();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found) return found;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    /// <summary>
    /// Keeps the place while an older page is asked for: rows are added above, so the scroll
    /// offset must grow by the same amount or what the person was reading jumps away.
    /// </summary>
    private void LoadOlderKeepingPlace(Action load)
    {
        if (!ViewModel.HasMore) return;
        var fromBottom = messagesScroll is { } scroll ? scroll.ScrollableHeight - scroll.VerticalOffset : -1;
        load();
        if (fromBottom < 0) return;
        keepFromBottom = fromBottom;
        keepTries = 0;
        Messages.LayoutUpdated -= RestoreOlderPlace;
        Messages.LayoutUpdated += RestoreOlderPlace;
    }

    private void RestoreOlderPlace(object? sender, object e)
    {
        if (keepFromBottom < 0 || messagesScroll is not { } scroll)
        {
            Messages.LayoutUpdated -= RestoreOlderPlace;
            return;
        }
        // The page may never come (offline): stop watching after a while.
        if (++keepTries > 900)
        {
            keepFromBottom = -1;
            Messages.LayoutUpdated -= RestoreOlderPlace;
            return;
        }
        var wanted = scroll.ScrollableHeight - keepFromBottom;
        if (wanted <= scroll.VerticalOffset + 1) return;
        keepFromBottom = -1;
        Messages.LayoutUpdated -= RestoreOlderPlace;
        DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, wanted, null, disableAnimation: true));
    }

    /// <summary>The messages stop above the floating composer, not at a fixed guess (web .solo .log).</summary>
    private void UpdateSoloPadding()
    {
        if (!solo) return;
        var height = BottomDock.ActualHeight;
        if (height <= 0) height = 122;
        Messages.Padding = new Thickness(10, 62, 10, Math.Max(72, height + 10));
    }

    /// <summary>
    /// The character screen's list edge fade: a gradient mask over the list itself (FadeMask), on while solo
    /// is on. Where the system cannot draw one, the list shows whole and the old per-row fade stays.
    /// </summary>
    private void ApplyMessageMask()
    {
        if (!solo)
        {
            fadeMask?.Dispose();
            fadeMask = null;
            MessagesHost.Opacity = 1;
            return;
        }
        if (maskFailed) return;
        if (fadeMask is not null)
        {
            fadeMask.Update();
            return;
        }
        try
        {
            fadeMask = new FadeMask(Messages, MessagesHost, MessagesMask, SoloBar, BottomDock);
        }
        catch
        {
            fadeMask = null;
            maskFailed = true;
            MessagesHost.Opacity = 1;
        }
    }

    private void QueueBubbleFade()
    {
        if (bubbleFadeQueued) return;
        bubbleFadeQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            bubbleFadeQueued = false;
            ApplyBubbleFade();
        });
    }

    /// <summary>
    /// The web's .solo .log.fade-top: with the character on, messages fade away as they reach the top
    /// of the list. The rows themselves become transparent (no black gradient painted over them).
    /// </summary>
    private void ApplyBubbleFade()
    {
        if (Messages.ItemsPanelRoot is not Panel panel) return;
        // While the gradient mask works, the rows themselves stay fully opaque: the mask fades
        // their tops under the bar, which whole-row opacity can never do for one long answer.
        if (fadeMask is not null)
        {
            foreach (var child in panel.Children)
            {
                if (child is UIElement element) element.Opacity = 1;
            }
            return;
        }
        var fade = solo && messagesScroll is { VerticalOffset: > 8 };
        foreach (var child in panel.Children)
        {
            if (child is not UIElement element) continue;
            if (!fade)
            {
                element.Opacity = 1;
                continue;
            }
            double top;
            try
            {
                top = element.TransformToVisual(Messages).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            }
            catch
            {
                element.Opacity = 1;
                continue;
            }
        var height = (element as FrameworkElement)?.ActualHeight ?? 0;
        // mask-image: transparent 0-18% of the log's height, opaque from 46%, linear in between.
        var shown = Messages.ActualHeight;
        var progress = shown <= 0 ? 0 : (top + height / 2) / shown;
        var opacity = Math.Clamp((progress - 0.18) / (0.46 - 0.18), 0, 1);
        element.Opacity = shown <= 0 ? 1 : opacity;
        }
    }

    /// <summary>Colours shared by every bubble, recoloured in place (so open rows follow without a rebuild).</summary>
    private void PaintChatBrushes()
    {
        Set("MimiChatTxBrush", solo ? "SoloTx" : "Panel");
        Set("MimiChatTxLineBrush", solo ? "SoloTxLine" : "LineSoft");
        Set("MimiChatUserBrush", solo ? "SoloUser" : "User");
        Set("MimiChatUserLineBrush", solo ? "SoloUser" : "UserLine");
        Set("MimiChatInkBrush", "Ink");
        Set("MimiChatUserInkBrush", solo ? "SoloUserInk" : "Ink");
        Set("MimiChatTimeBrush", solo ? "SoloTime" : "Faint");
        Set("MimiChatUserTimeBrush", solo ? "SoloUserTime" : "Faint");
        if (Application.Current.Resources["MimiChatMetaBrush"] is SolidColorBrush meta)
        {
            meta.Color = solo && stageView is { HasSomething: true } ? Theme.ColorOf("Glass") : Microsoft.UI.Colors.Transparent;
        }
    }

    private static void Set(string key, string color)
    {
        if (Application.Current.Resources[key] is SolidColorBrush brush) brush.Color = Theme.ColorOf(color);
    }

    /// <summary>The web's .solo .stage .fade: transparent at the top, 22% halfway, 60% of the stage colour at the bottom.</summary>
    private static LinearGradientBrush FadeBrush()
    {
        var color = ((SolidColorBrush)Theme.Brush("SoloFade")).Color;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, color.R, color.G, color.B), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)(color.A * 0.22), color.R, color.G, color.B), Offset = 0.5 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)(color.A * 0.6), color.R, color.G, color.B), Offset = 1 });
        return brush;
    }

    private void Meter()
    {
        var context = ViewModel.Timeline.Context;
        ContextMeter.Visibility = context is { WindowTokens: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (context is { WindowTokens: > 0 }) ContextMeter.Value = Math.Min(100, 100.0 * context.UsedTokens / context.WindowTokens);
        ContextPct.Text = context is { WindowTokens: > 0 } ? $"{Math.Round(ContextMeter.Value)}%" : "";
        var model = ViewModel.ModelOverride;
        ModelButton.Visibility = ViewModel.CanPickModel ? Visibility.Visible : Visibility.Collapsed;
        ModelButton.Content = model.Length > 0 ? $"{MessageFormat.Preview(model[(model.LastIndexOf('/') + 1)..], 28)} ▾" : $"{Loc.T("chat.model")} ▾";
    }

    private void RefreshStage()
    {
        if (app is null || stage is null || stageView is null) return;
        if (ViewModel.ChatId == 0)
        {
            stageView.Visibility = Visibility.Collapsed;
            scene?.Update(null, null);
            return;
        }
        stageView.Visibility = Visibility.Visible;
        stageView.Update(stage, Look, CharacterOn, DirectAgent(), mood);
        var direct = DirectAgent();
        scene?.Update(direct, direct is not null && stage.Agent(direct) is { } agent ? agent.S("status.situation") : null);
    }

    /// <summary>The newest reply drives the picture (its last emoji) and the 3D character's mouth.</summary>
    private void OnGrew()
    {
        if (ViewModel.Items.Count == 0) return;
        string? text = ViewModel.Items[^1] switch
        {
            LiveItem live => string.Concat(live.Parts.OfType<string>()),
            MessageItem { IsUser: false } message => message.Text,
            _ => null,
        };
        if (text is null) return;
        if (ViewModel.Items[^1] is LiveItem) stageView?.Talk();
        var key = StageData.LastEmojiKey(text);
        if (key is not null && key != mood)
        {
            mood = key;
            RefreshStage();
        }
    }

    private void OnCharacter(object sender, RoutedEventArgs e)
    {
        if (app is null || ViewModel.ChatId == 0) return;
        EditLook().Character = CharacterButton.IsChecked == true;
        app.LookChanged();
    }

    // ---------- the panel: ข้อมูล / หน้าตา ----------

    private void OnRail(object sender, RoutedEventArgs e) => OpenRail("status", sender as FrameworkElement);

    /// <summary>The floating settings panel of a wide window, opened on one tab (the RailButton starts on
    /// status; "/tools" in the composer asks for the tools tab instead of a full page).</summary>
    private void OpenRail(string firstTab, FrameworkElement? sender)
    {
        if (app is null || ViewModel.ChatId == 0) return;
        if (ActualWidth < SettingsPageBelow)
        {
            OpenSettingsPage(firstTab == "status" ? null : firstTab);
            return;
        }
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var tab = firstTab;
        var lookTab = "text";
        var flyout = new Flyout { Placement = Controls.LayoutDirection.TrailingEdge };
        void Paint()
        {
            // The panel fits the window: two tiles of 140px plus their spacing never overflow the frame.
            var panel = new StackPanel { Spacing = 14, Width = 346, Padding = new Thickness(0, 0, 16, 0) };
            panel.Children.Add(Ui.Seg<string>([("status", Loc.T("chat.rail_status")), ("look", Loc.T("chat.look")), ("tools", Loc.T("tools.tab")), ("info", Loc.T("chat.rail_info"))], tab, next =>
            {
                tab = next;
                Paint();
            }, "rail", tipFor: SectionTitle));
            ViewModel.WantsContextDetail = false;
            if (tab == "status") StatusAndContext(panel, Paint, StatusPanel);
            else if (tab == "look") LookPanel(panel, Paint, lookTab, next => { lookTab = next; Paint(); });
            else if (tab == "tools") ToolsPanel(panel);
            else InfoPanel(panel);
            body.Content = panel;
        }
        Paint();
        railRepaint = Paint;
        // A shell of our own: the flyout presenter's default background is opaque, and the web fades the
        // panel to 16% while a size/position slider is held so the character can be seen.
        // Tall as the window allows (was a fixed 560: the look sections always ran past it into a long scroll).
        var railHeight = Math.Clamp((XamlRoot?.Size.Height ?? 760) - 180, 320, 760);
        var scroll = Ui.Scroll(body, railHeight);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroll, "rail-scroll");
        var shell = new Border { Background = Theme.Brush("Panel"), CornerRadius = new CornerRadius(14), Padding = new Thickness(14), Child = scroll };
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        flyout.FlyoutPresenterStyle = presenter;
        flyout.Content = shell;
        railPeek = peek => shell.Opacity = peek ? 0.16 : 1;
        // A new uploaded background arrives after the panel is open: redraw its thumbnails.
        // An agent's status can change any moment too: the status tab refreshes its boxes in
        // place (a full repaint would drop the box the person is editing right now).
        void StageChanged() => DispatcherQueue.TryEnqueue(() =>
        {
            if (tab == "status" && statusBoxes.Count > 0) SyncStatusBoxes();
            else Paint();
        });
        if (stage is not null) stage.Changed += StageChanged;
        // The model finished loading (or could not): the position sliders are the camera's now, or the picture's again.
        void ThreeDChanged() => DispatcherQueue.TryEnqueue(() => { if (tab == "look") Paint(); });
        if (stageView is not null) stageView.ThreeDChanged += ThreeDChanged;
        // The breakdown arrives after the half is already drawn.
        void DetailArrived(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ViewModel.ContextDetail)) DispatcherQueue.TryEnqueue(() => { if (tab == "status" && statusHalf == "context") Paint(); });
        }
        ViewModel.PropertyChanged += DetailArrived;
        flyout.Closed += (_, _) =>
        {
            ViewModel.PropertyChanged -= DetailArrived;
            ViewModel.WantsContextDetail = false;
            railPeek = null;
            railRepaint = null;
            if (stage is not null) stage.Changed -= StageChanged;
            if (stageView is not null) stageView.ThreeDChanged -= ThreeDChanged;
        };
        // The header's button, or the glass one on the character screen.
        flyout.ShowAt(sender ?? RailButton);
    }

    private void OnSoloBack(object sender, RoutedEventArgs e) => App.Instance?.ShowChats();

    private void OnSoloHelp(object sender, RoutedEventArgs e) => App.Instance?.ShowHelp("chat");

    /// <summary>The status half of a wide window's first tab: the agent's live status, then search and sessions.</summary>
    private void StatusPanel(StackPanel panel)
    {
        CurrentStatusPanel(panel);
        SessionPanel(panel);
    }

    private void SessionPanel(StackPanel panel)
    {
        var chat = ViewModel.Chat;
        if (chat is null) return;
        panel.Children.Add(Ui.Row(6,
            Ui.Button(Loc.T("chat.search_this_chat"), () =>
            {
                CloseSettings();
                App.Instance?.ShowSearch();
            }, "ghost", "rail-search"),
            Ui.Button(Loc.T("chat.new_session"), () =>
            {
                CloseSettings();
                ViewModel.NewSession();
            }, "ghost", "rail-new-session")));

        panel.Children.Add(Ui.Section(Loc.T("chat.session_section")));
        var choices = ViewModel.SessionChoices;
        if (choices.Count == 0) panel.Children.Add(Ui.Hint(Loc.T("chat.no_session_yet_send_the_first")));
        else
        {
            var sessions = new StackPanel { Spacing = 3 };
            foreach (var (id, label, current, _, _, _, _) in choices.Take(50))
            {
                var row = new Button
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontSize = 12,
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(0),
                    Background = current ? Theme.Brush("AccentSoft") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Tag = id,
                };
                row.Click += (_, _) =>
                {
                    CloseSettings();
                    ViewModel.OpenSession((long)row.Tag);
                };
                sessions.Children.Add(row);
            }
            // Its own short scroll: up to fifty sessions must not push the rest of the tab away.
            panel.Children.Add(Ui.Scroll(sessions, 220));
        }

        // Chapters: sessions the person pinned as landmarks of this chat.
        panel.Children.Add(Ui.Section(Loc.T("chat.chapters")));
        var chapters = choices.Where(choice => choice.Chapter).ToList();
        if (chapters.Count == 0) panel.Children.Add(Ui.Hint(Loc.T("chat.no_chapters_yet")));
        else
        {
            var list = new StackPanel { Spacing = 3 };
            foreach (var (id, label, current, _, _, _, _) in chapters)
            {
                var jump = new Button
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontSize = 12,
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(0),
                    Background = current ? Theme.Brush("AccentSoft") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                };
                jump.Click += (_, _) =>
                {
                    CloseSettings();
                    ViewModel.OpenSession(id);
                };
                list.Children.Add(jump);
            }
            panel.Children.Add(Ui.Scroll(list, 160));
        }

    }

    private void CurrentStatusPanel(StackPanel panel)
    {
        if (DirectAgent() is not { } name || stage?.Agent(name) is not { } agent) return;
        panel.Children.Add(Ui.Section(Loc.T("chat.current_status")));
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowIndex = 0;
        statusBoxes.Clear();
        foreach (var (key, label) in StatusKeys)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = Ui.Hint(Loc.T(label));
            caption.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(caption, rowIndex);
            grid.Children.Add(caption);
            var value = agent.S($"status.{key}");
            var box = new TextBox { Text = value, PlaceholderText = Loc.T("chat.not_set"), FontSize = 13 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Loc.T(label));
            box.LostFocus += (_, _) =>
            {
                if (box.Text != value)
                {
                    app!.Session.Send(ClientFrames.Json("status-set", new JsonObject { ["agent"] = name, ["key"] = key, ["value"] = box.Text.Trim() }));
                    // The answer comes back as a broadcast: repaint so every part (boxes, the
                    // situation button) shows the fresh state once this box is not focused.
                    DispatcherQueue.TryEnqueue(() => railRepaint?.Invoke());
                }
            };
            Grid.SetRow(box, rowIndex);
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            statusBoxes[key] = box;
            rowIndex++;
        }
        panel.Children.Add(grid);
        panel.Children.Add(Ui.Hint(Loc.T("chat.editable_the_agent_normally_updates_it")));
        if (agent.S("status.situation").Length > 0)
        {
            panel.Children.Add(Ui.Button(Loc.T("chat.remove_the_scene_picture_from_the"), () =>
                app!.Session.Send(ClientFrames.Json("status-set", new JsonObject { ["agent"] = name, ["key"] = "situation", ["value"] = "" })), "ghost"));
        }
    }

    /// <summary>The agent's status changed while the panel is open: refresh the boxes in place,
    /// leaving the one being edited alone (app.js renders the rail again on every 'status' frame).</summary>
    private void SyncStatusBoxes()
    {
        if (DirectAgent() is not { } name || stage?.Agent(name) is not { } agent) return;
        foreach (var (key, box) in statusBoxes)
        {
            if (box.FocusState != FocusState.Unfocused) continue;
            box.Text = agent.S($"status.{key}");
        }
    }

    /// <summary>The web's info tab: who the chat is with, the prompt switch, CSV and delete.
    /// Left-aligned like the other tabs (it used to centre everything, which read as pasted on).</summary>
    private void InfoPanel(StackPanel panel, bool withDelete = true)
    {
        var chat = ViewModel.Chat;
        if (chat is null) return;
        var title = Ui.Title(app!.Session.ChatTitle(chat));
        panel.Children.Add(title);
        var kind = Ui.Hint(chat.Kind == "direct" ? Loc.T("chat.one_to_one_chat") : Loc.T("chat.group_chat_members", ("list", string.Join(", ", (chat.Agents ?? []).Select(app.Session.AgentName)))));
        panel.Children.Add(kind);
        if (DirectAgent() is { } name && stage?.Agent(name) is { } agent)
        {
            // The web's who-card: the face, the name and the description, the edit button under them.
            var card = new StackPanel { Spacing = 6 };
            var avatar = new Avatar { Path = AvatarPath(name, agent), Initial = MessageFormat.Initial(app.Session.AgentName(name)), Size = 56 };
            var shownName = new TextBlock { Text = app.Session.AgentName(name), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextWrapping = TextWrapping.Wrap };
            card.Children.Add(avatar);
            card.Children.Add(shownName);
            if (agent.S("description").Length > 0)
            {
                card.Children.Add(new TextBlock { Text = agent.S("description"), FontSize = 13, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
            }
            var edit = Ui.Button(Loc.T("chat.edit_agent"), () => App.Instance?.ShowManage(Page.Agents), "ghost", "rail-edit-agent");
            card.Children.Add(edit);
            panel.Children.Add(card);
        }
        else if (chat.Kind == "group")
        {
            var members = Ui.Section(Loc.T("chat.members"));
            panel.Children.Add(members);
            foreach (var member in chat.AgentNames)
            {
                var info = stage?.Agent(member) is { } entry ? entry : default;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new Avatar { Path = info.ValueKind == JsonValueKind.Object ? AvatarPath(member, info) : null, Initial = MessageFormat.Initial(app.Session.AgentName(member)), Size = 28 });
                row.Children.Add(new TextBlock { Text = app.Session.AgentName(member), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush("Ink2") });
                panel.Children.Add(row);
            }
            var editGroup = Ui.Button(Loc.T("chat.edit_group"), () => _ = EditChat(), "ghost");
            panel.Children.Add(editGroup);
        }

        var display = Ui.Section(Loc.T("chat.display"));
        panel.Children.Add(display);
        var prompt = new ToggleSwitch { Header = Loc.T("chat.show_prompt_tools"), IsOn = app.Config.ShowPrompt, OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off") };
        prompt.Toggled += (_, _) =>
        {
            app.Config.ShowPrompt = prompt.IsOn;
            app.SaveConfig(later: true);
            showPrompt = prompt.IsOn;
            RefreshRows();
        };
        panel.Children.Add(prompt);
        panel.Children.Add(Ui.Hint(Loc.T("chat.turn_off_to_hide_tool_and")));
        var csv = Ui.Button(Loc.T("chat.download_chat_as_csv"), () => _ = App.Instance?.Download($"/api/export/chat/{ViewModel.ChatId}.csv", $"mimi-chat-{ViewModel.ChatId}.csv"), "ghost");
        panel.Children.Add(csv);
        if (!withDelete) return;
        // Danger in the theme's Bad colour, like the narrow page's delete row — not a plain ghost pill.
        var delete = Ui.Button(Loc.T("chat.delete_chat"), () => _ = DeleteChat(), "ghost");
        delete.Foreground = Theme.Brush("Bad");
        panel.Children.Add(delete);
    }

    private string? AvatarPath(string name, JsonElement agent) =>
        agent.S("avatar") is { Length: > 0 } stamp ? Mimi.Core.Net.MimiApi.AgentImagePath(name, "avatar", stamp) : null;

    private void LookPanel(StackPanel panel, Action repaint, string lookTab, Action<string> setTab)
    {
        void Changed()
        {
            app!.LookChanged();
            repaint();
        }
        // One part at a time, as the narrow settings page presents them: stacked in one column the three
        // parts ran far past the flyout and the background picker sat below its fold.
        panel.Children.Add(Ui.Seg<string>([("text", Loc.T("chat.tab_text")), ("character", Loc.T("chat.character")), ("background", Loc.T("chat.tab_background"))], lookTab, setTab, "rail-look-tab", tipFor: part => part switch
        {
            "text" => Loc.T("chat.look"),
            "character" => Loc.T("chat.character"),
            "background" => Loc.T("chat.this_chats_background"),
            _ => part,
        }));
        switch (lookTab)
        {
            case "character": CharacterPanel(panel, Changed); break;
            case "background": BackgroundPanel(panel, Changed); break;
            default: TextThemePanel(panel, Changed); break;
        }
    }

    private void TextThemePanel(StackPanel panel, Action Changed)
    {
        var look = Look;
        panel.Children.Add(Ui.Hint(Loc.T("chat.this_chats_look_is_remembered_separately")));
        panel.Children.Add(Ui.Section(Loc.T("chat.text_size")));
        panel.Children.Add(Ui.Seg<int>([(0, Loc.T("common.small")), (1, Loc.T("common.normal")), (2, Loc.T("common.large"))], look.TextSize ?? app!.Config.TextSize, size =>
        {
            EditLook().TextSize = size;
            Changed();
        }, "chat-size"));
        panel.Children.Add(Ui.Section(Loc.T("chat.this_chats_theme")));
        panel.Children.Add(Ui.Seg<string>([("", Loc.T("chat.follow_the_app")), ("light", Loc.T("common.light")), ("dark", Loc.T("common.dark"))], look.Theme ?? "", theme =>
        {
            EditLook().Theme = theme.Length == 0 ? null : theme;
            Changed();
        }, "chat-theme"));
        if (!look.IsEmpty)
        {
            panel.Children.Add(Ui.Button(Loc.T("chat.use_the_apps_values_clear_this"), () =>
            {
                app!.Config.ForgetLook(ViewModel.ChatId);
                Changed();
            }, "ghost"));
        }
    }

    private void CharacterPanel(StackPanel panel, Action Changed)
    {
        var look = Look;
        if (DirectAgent() is not null)
        {
            panel.Children.Add(Ui.Section(Loc.T("chat.character")));
            panel.Children.Add(Ui.Seg<bool>([(true, Loc.T("common.show")), (false, Loc.T("common.hide"))], CharacterOn, on =>
            {
                EditLook().Character = on;
                Changed();
            }, "chat-character"));
            if (CharacterOn)
            {
                panel.Children.Add(Ui.Section(Loc.T("chat.chat_over_the_character")));
                panel.Children.Add(Ui.Seg<int>([(0, Loc.T("chat.hidden")), (1, Loc.T("chat.2_latest_messages")), (2, Loc.T("chat.all"))], look.Bubbles ?? 2, level =>
                {
                    EditLook().Bubbles = level;
                    Changed();
                }, "chat-bubbles"));
                // The web's ranges: size/zoom 0.1–10× and slide ±300%; the 3D camera also turns ±180° and tilts ±89°.
                if (stageView?.ThreeD == true)
                {
                    panel.Children.Add(Ui.Section(Loc.T("chat.character_position_3d")));
                    panel.Children.Add(Slider(Loc.T("chat.turn"), look.CameraYaw, -180, 180, value => EditLook().CameraYaw = value, "chat-yaw", "°"));
                    panel.Children.Add(Slider(Loc.T("chat.tilt"), look.CameraPitch, -89, 89, value => EditLook().CameraPitch = value, "chat-pitch", "°"));
                    panel.Children.Add(Slider(Loc.T("chat.zoom"), look.CameraZoom * 100, 10, 1000, value => EditLook().CameraZoom = value / 100, "chat-zoom", "×"));
                    panel.Children.Add(Slider(Loc.T("chat.left_right"), look.CameraX, -300, 300, value => EditLook().CameraX = value, "chat-x"));
                    panel.Children.Add(Slider(Loc.T("chat.down_up"), look.CameraY, -300, 300, value => EditLook().CameraY = value, "chat-y"));
                    panel.Children.Add(Ui.Button(Loc.T("chat.reset_position"), () =>
                    {
                        var edited = EditLook();
                        edited.CameraYaw = 0;
                        edited.CameraPitch = 0;
                        edited.CameraZoom = 1;
                        edited.CameraX = 0;
                        edited.CameraY = 0;
                        Changed();
                    }, "ghost", "chat-view-reset"));
                }
                else
                {
                    panel.Children.Add(Ui.Section(Loc.T("chat.character_position_2d")));
                    panel.Children.Add(Slider(Loc.T("chat.size"), look.Zoom * 100, 10, 1000, value => EditLook().Zoom = value / 100, "chat-zoom", "×"));
                    panel.Children.Add(Slider(Loc.T("chat.left_right"), look.X, -300, 300, value => EditLook().X = value, "chat-x"));
                    panel.Children.Add(Slider(Loc.T("chat.down_up"), look.Y, -300, 300, value => EditLook().Y = value, "chat-y"));
                    panel.Children.Add(Ui.Button(Loc.T("chat.reset_position"), () =>
                    {
                        var edited = EditLook();
                        edited.Zoom = 1;
                        edited.X = 0;
                        edited.Y = 0;
                        Changed();
                    }, "ghost", "chat-view-reset"));
                }
            }
        }
    }

    private Slider Slider(string label, double value, double min, double max, Action<double> set, string? id = null, string unit = "%")
    {
        var shown = new TextBlock { Text = Show(value, unit), FontSize = 11, Foreground = Theme.Brush("Muted"), HorizontalAlignment = HorizontalAlignment.Right };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Theme.Brush("Ink2") });
        Grid.SetColumn(shown, 1);
        header.Children.Add(shown);
        var slider = new Slider { Header = header, Minimum = min, Maximum = max, Value = value, StepFrequency = 1 };
        if (id is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(slider, id);
        slider.ValueChanged += (_, args) =>
        {
            shown.Text = Show(args.NewValue, unit);
            set(args.NewValue);
            app!.SaveConfig(later: true);
            RefreshStage();
        };
        // While a slider is held the panel fades, as the web's rail.peek does.
        void Peek(bool on) => railPeek?.Invoke(on);
        slider.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Peek(true)), true);
        slider.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Peek(false)), true);
        slider.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Peek(false)), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Peek(false)), true);
        return slider;
    }

    private static string Show(double value, string unit) => unit switch
    {
        "×" => $"{value / 100:0.00}×",
        "°" => $"{Math.Round(value)}°",
        _ => $"{Math.Round(value)}%",
    };

    /// <summary>The chat's own background, created on first use, set to <paramref name="kind"/>.</summary>
    private JsonObject EditBackground(string kind)
    {
        var edited = EditLook();
        edited.Background ??= new JsonObject { ["color"] = "#1b1d22", ["from"] = "#1b1d22", ["to"] = "#3a2d28", ["angle"] = 135, ["preset"] = "floral" };
        edited.Background["type"] = kind;
        return edited.Background;
    }

    /// <summary>The chat's own background (feature-backgrounds.js chatPanel): a preview, then none, a colour, a gradient, a preset scene or an uploaded one.</summary>
    private void BackgroundPanel(StackPanel panel, Action changed)
    {
        var look = Look;
        var current = look.Background?.Str("type") is { Length: > 0 } type ? type : "default";
        panel.Children.Add(Ui.Section(Loc.T("chat.this_chats_background")));
        panel.Children.Add(Ui.Hint(Loc.T("chat.choose_this_chats_background_uploads_and")));
        panel.Children.Add(BackgroundPreview(look.Background, current));
        var kinds = new List<(string, string)> { ("default", Loc.T("chat.follow_the_app")), ("none", Loc.T("chat.none")), ("solid", Loc.T("chat.solid_colour")), ("gradient", Loc.T("chat.gradient")), ("preset", Loc.T("chat.app_pictures")), ("upload", Loc.T("chat.upload_2")) };
        // Thai labels never fit three to a row of a 330 px panel: two per row (the web's .seg.bgtabs) keeps every choice readable.
        panel.Children.Add(Ui.Seg<string>(kinds, current, kind =>
        {
            if (kind == "default")
            {
                EditLook().Background = null;
            }
            else
            {
                var background = EditBackground(kind);
                if (kind == "preset" && background.Str("preset").Length == 0) background["preset"] = "floral";
                if (kind == "upload" && background.Str("upload").Length == 0 && stage!.Scenes.FirstOrDefault(scene => scene.S("image").Length > 0) is { ValueKind: System.Text.Json.JsonValueKind.Object } first)
                {
                    background["upload"] = first.S("id");
                }
            }
            changed();
        }, "chat-bg", columns: 2));
        var background = look.Background;
        if (background is null) return;
        BackgroundKind(panel, current, background, changed);
        // The time spans come after the main choice, whatever it is (feature-backgrounds.js scheduleBox).
        RulesPanel(panel, changed);
    }

    private FrameworkElement BackgroundPreview(JsonObject? background, string current)
    {
        // 16:9 at whatever width the panel has (the web's aspect-ratio), framed like the other cards.
        var preview = new Border
        {
            Height = 160,
            CornerRadius = new CornerRadius(12),
            BorderBrush = Theme.Brush("Line"),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("Raised"),
        };
        preview.SizeChanged += (_, size) =>
        {
            var height = Math.Round(size.NewSize.Width * 9 / 16);
            if (height > 0 && Math.Abs(preview.Height - height) > 0.5) preview.Height = height;
        };
        var caption = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = Theme.Brush("Muted"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(12),
        };
        preview.Child = caption;
        if (background is null || current == "default")
        {
            caption.Text = Loc.T("chat.follow_the_app_this_chat_has");
            return preview;
        }
        switch (current)
        {
            case "none":
                caption.Text = Loc.T("chat.no_background");
                break;
            case "solid":
                preview.Background = new SolidColorBrush(Theme.Parse(background.Str("color")) ?? Microsoft.UI.Colors.Black);
                caption.Text = "";
                break;
            case "gradient":
                preview.Background = Gradient(background);
                caption.Text = "";
                break;
            case "preset":
                var preset = background.Str("preset");
                if (File.Exists(StageData.PresetFile(preset)))
                {
                    // Decoded at the preview's size, not the scene's (WP4 S1).
                    var scale = XamlRoot?.RasterizationScale ?? 1.0;
                    var shown = Math.Max(preview.ActualWidth, 330);
                    preview.Background = new ImageBrush { ImageSource = LocalAt(StageData.PresetFile(preset), (int)Math.Ceiling(shown * scale), (int)Math.Ceiling(shown * 9.0 / 16 * scale)), Stretch = Stretch.UniformToFill };
                    caption.Text = "";
                }
                else caption.Text = Loc.T("chat.this_background_has_no_picture_yet");
                break;
            case "upload":
                var scene = stage?.Scenes.FirstOrDefault(item => item.S("id") == background.Str("upload") && item.S("image").Length > 0);
                if (scene is { ValueKind: JsonValueKind.Object } chosen)
                {
                    _ = SetPreviewImage(preview, $"/api/background-image/{Uri.EscapeDataString(chosen.S("id"))}?v={Uri.EscapeDataString(chosen.S("image"))}");
                    caption.Text = "";
                }
                else caption.Text = Loc.T("chat.no_uploaded_picture_yet");
                break;
        }
        return preview;
    }

    /// <summary>A local file decoded at the size it is shown (WP4 S1).</summary>
    private static BitmapImage LocalAt(string file, int widthPx, int heightPx)
    {
        var bitmap = new BitmapImage();
        if (widthPx > 0) bitmap.DecodePixelWidth = Mimi.Core.Net.ImageRequest.Bucket(widthPx);
        if (heightPx > 0) bitmap.DecodePixelHeight = Mimi.Core.Net.ImageRequest.Bucket(heightPx);
        bitmap.UriSource = new Uri(file);
        return bitmap;
    }

    private async Task SetPreviewImage(Border preview, string path)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var shown = Math.Max(preview.ActualWidth, 330);
        var bitmap = await (app?.Images.Get(path, (int)Math.Ceiling(shown * scale), (int)Math.Ceiling(shown * 9.0 / 16 * scale)) ?? Task.FromResult<BitmapImage?>(null));
        if (bitmap is not null) preview.Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill };
    }

    private static LinearGradientBrush Gradient(JsonObject background)
    {
        var from = Theme.Parse(background.Str("from")) ?? Microsoft.UI.Colors.Black;
        var to = Theme.Parse(background.Str("to")) ?? Microsoft.UI.Colors.Black;
        var angle = background["angle"] is JsonValue value && value.TryGetValue<double>(out var degrees) ? degrees : 135;
        var radians = (angle - 90) * Math.PI / 180;
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5 - Math.Cos(radians) / 2, 0.5 - Math.Sin(radians) / 2),
            EndPoint = new Windows.Foundation.Point(0.5 + Math.Cos(radians) / 2, 0.5 + Math.Sin(radians) / 2),
            GradientStops =
            {
                new GradientStop { Color = from, Offset = 0 },
                new GradientStop { Color = to, Offset = 1 },
            },
        };
    }

    private void BackgroundKind(StackPanel panel, string current, JsonObject background, Action changed)
    {
        switch (current)
        {
            case "solid":
                panel.Children.Add(Ui.Field(Loc.T("chat.background_colour"), Swatch(background.Str("color"), value =>
                {
                    EditBackground("solid")["color"] = value;
                    changed();
                })));
                break;
            case "gradient":
                GradientEditor(panel, background, changed);
                break;
            case "preset":
                PresetGrid(panel, background, changed);
                break;
            case "upload":
                UploadGrid(panel, background, changed);
                break;
        }
    }

    /// <summary>The web's three-column row: start colour, end colour, angle (.bgedit.grid3).</summary>
    private void GradientEditor(StackPanel panel, JsonObject background, Action changed)
    {
        var angle = background["angle"] is JsonValue value && value.TryGetValue<double>(out var degrees) ? degrees : 135;
        var box = new NumberBox
        {
            Value = Math.Clamp(angle, 0, 360),
            Minimum = 0,
            Maximum = 360,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 0,
        };
        box.ValueChanged += (_, args) =>
        {
            if (double.IsNaN(args.NewValue) || Math.Abs(args.NewValue - args.OldValue) < 0.01) return;
            EditBackground("gradient")["angle"] = Math.Round(Math.Clamp(args.NewValue, 0, 360));
            changed();
        };
        var row = new Grid { ColumnSpacing = 8 };
        for (var column = 0; column < 3; column++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var from = Ui.Field(Loc.T("chat.start_colour"), Swatch(background.Str("from"), color =>
        {
            EditBackground("gradient")["from"] = color;
            changed();
        }));
        var to = Ui.Field(Loc.T("chat.end_colour"), Swatch(background.Str("to"), color =>
        {
            EditBackground("gradient")["to"] = color;
            changed();
        }));
        var degreesField = Ui.Field(Loc.T("chat.angle"), box);
        Grid.SetColumn(to, 1);
        Grid.SetColumn(degreesField, 2);
        row.Children.Add(from);
        row.Children.Add(to);
        row.Children.Add(degreesField);
        panel.Children.Add(row);
    }

    /// <summary>
    /// A colour as a full-width swatch with its hex (the web's input[type=color], 32 px high); a click opens the picker
    /// in a flyout instead of leaving a ring wheel bigger than the panel in the middle of it.
    /// </summary>
    private static FrameworkElement Swatch(string value, Action<string> set)
    {
        var color = Theme.Parse(value) ?? Microsoft.UI.Colors.Black;
        var hex = new TextBlock { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var fill = new SolidColorBrush(color);
        void Show(Windows.UI.Color shown)
        {
            fill.Color = shown;
            hex.Text = $"#{shown.R:x2}{shown.G:x2}{shown.B:x2}";
            // Black text on a light swatch, white on a dark one.
            hex.Foreground = new SolidColorBrush((0.299 * shown.R + 0.587 * shown.G + 0.114 * shown.B) > 150 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        }
        Show(color);
        var picker = new ColorPicker
        {
            Color = color,
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
        };
        picker.ColorChanged += (_, args) =>
        {
            Show(args.NewColor);
            set($"#{args.NewColor.R:x2}{args.NewColor.G:x2}{args.NewColor.B:x2}");
        };
        var button = new Button
        {
            Content = hex,
            Background = fill,
            BorderBrush = Theme.Brush("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            Padding = new Thickness(4, 0, 4, 0),
            Flyout = new Flyout { Content = picker },
        };
        return button;
    }

    /// <summary>The web's two-column grid (.bgpresets): every tile the same width, a 16:9 picture over its name.</summary>
    private static Grid TileGrid(IReadOnlyList<FrameworkElement> tiles)
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var index = 0; index < tiles.Count; index++)
        {
            if (index % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(tiles[index], index / 2);
            Grid.SetColumn(tiles[index], index % 2);
            grid.Children.Add(tiles[index]);
        }
        return grid;
    }

    /// <summary>One picture tile: the picture at 16:9 across the tile's width, its name under it, the chosen one outlined.</summary>
    private static Button PictureTile(Image image, string label, bool chosen, Action pick)
    {
        var frame = new Border { CornerRadius = new CornerRadius(7), Child = image, Background = Theme.Brush("Bg"), Height = 64 };
        frame.SizeChanged += (_, size) =>
        {
            var height = Math.Round(size.NewSize.Width * 9 / 16);
            if (height > 0 && Math.Abs(frame.Height - height) > 0.5) frame.Height = height;
        };
        image.Stretch = Stretch.UniformToFill;
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(frame);
        body.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Theme.Brush("Ink2"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var tile = new Button
        {
            Content = body,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(chosen ? 2 : 1),
            BorderBrush = chosen ? Theme.Brush("Accent") : Theme.Brush("Line"),
            Background = Theme.Brush("Panel"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        tile.Click += (_, _) => pick();
        return tile;
    }

    private void PresetGrid(StackPanel panel, JsonObject background, Action changed)
    {
        var current = background.Str("preset");
        var tiles = new List<FrameworkElement>();
        foreach (var (id, label) in StageData.Presets)
        {
            var image = new Image();
            // A tile is ~150 DIP wide: decoded at that (WP4 S1), not at the scene's full size.
            if (File.Exists(StageData.PresetFile(id))) image.Source = LocalAt(StageData.PresetFile(id), 256, 256);
            var preset = id;
            tiles.Add(PictureTile(image, label, current == id, () =>
            {
                EditBackground("preset")["preset"] = preset;
                changed();
            }));
        }
        panel.Children.Add(TileGrid(tiles));
    }

    private void UploadGrid(StackPanel panel, JsonObject background, Action changed)
    {
        var current = background.Str("upload");
        var scenes = stage?.Scenes.Where(scene => scene.S("image").Length > 0).ToList() ?? [];
        panel.Children.Add(Ui.Button(Loc.T("chat.upload_a_picture_from_this_computer"), () => _ = UploadBackground(changed), id: "chat-bg-upload"));
        panel.Children.Add(Ui.Hint(Loc.T("chat.png_jpeg_webp_or_gif_12")));
        if (scenes.Count == 0)
        {
            panel.Children.Add(Ui.Hint(Loc.T("chat.no_uploaded_picture_in_this_chat")));
            return;
        }
        var tiles = new List<FrameworkElement>();
        foreach (var scene in scenes)
        {
            var id = scene.S("id");
            var image = new Image();
            _ = LoadBackgroundImage(image, $"/api/background-image/{Uri.EscapeDataString(id)}?v={Uri.EscapeDataString(scene.S("image"))}");
            tiles.Add(PictureTile(image, scene.S("name") is { Length: > 0 } shown ? shown : id, current == id, () =>
            {
                EditBackground("upload")["upload"] = id;
                changed();
            }));
        }
        panel.Children.Add(TileGrid(tiles));
    }

    private async Task LoadBackgroundImage(Image image, string path)
    {
        // Tiles again: ~150×85 DIP on screen (WP4 S1).
        var bitmap = await (app?.Images.Get(path, 256, 256) ?? Task.FromResult<BitmapImage?>(null));
        if (bitmap is not null) image.Source = bitmap;
    }
}
