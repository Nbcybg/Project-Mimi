using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.ViewModels;

namespace Mimi.App.Views;

/// <summary>
/// The chat's settings in a narrow (upright) window: a page of its own over the chat, a list of rows that each open
/// one part. A wide window keeps the floating panel (<c>OnRail</c>); both draw their parts with the same methods.
/// </summary>
public sealed partial class ChatView
{
    /// <summary>Under this width the floating panel does not fit beside the chat.</summary>
    private const double SettingsPageBelow = 700;

    private Grid? settingsPage;
    private Action? settingsBack;
    private Action? settingsClose;

    /// <summary>One step back inside the settings page. False when it is not open, so the window goes on.</summary>
    internal bool SettingsBack()
    {
        if (settingsPage is null) return false;
        settingsBack?.Invoke();
        return true;
    }

    internal void CloseSettings() => settingsClose?.Invoke();

    private void OpenSettingsPage(string? first = null)
    {
        if (app is null || settingsPage is not null || Content is not Grid root) return;
        var chatId = ViewModel.ChatId;
        var section = first;

        var back = new Button { Style = Ui.Style("MimiHeaderButton"), Content = Ui.GlyphBack, Background = Theme.Brush("Panel") };
        AutomationProperties.SetAutomationId(back, "SettingsPageBack");
        AutomationProperties.SetName(back, Loc.T("common.back_2"));
        var heading = new TextBlock { FontSize = 21, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var header = new Grid { Padding = new Thickness(14, 12, 14, 18), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(back);
        Grid.SetColumn(heading, 1);
        header.Children.Add(heading);

        // The right padding is wider than the scroll bar, so it never lies over a button. Centred on purpose:
        // in the scroll viewer the capped column otherwise took its width from its widest child and could sit
        // offset with its right edge clipped after the window shrank (horizontal scrolling is off in Ui.Scroll).
        var body = new StackPanel { Spacing = 14, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18, 16, 20, 28) };
        var scroll = Ui.Scroll(body);
        // Centred alone would take the widest child's width (a narrow strip at any window size), so the
        // column's width is the viewport's, capped: full-bleed on a portrait window, centred past 520.
        scroll.SizeChanged += (_, args) => body.Width = Math.Min(args.NewSize.Width, 520);
        AutomationProperties.SetAutomationId(scroll, "rail-scroll");
        // The chat view is in the system's font for the messages; the app's own pages are in the app's font.
        var appFont = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["MimiFont"];
        heading.FontFamily = appFont;
        scroll.FontFamily = appFont;
        var sheet = new Border { Background = Theme.Brush("Panel"), CornerRadius = new CornerRadius(26, 26, 0, 0), Child = scroll };

        var page = new Grid { Background = Theme.Brush("Bg") };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var glow = new OrnamentView { Kind = OrnamentKind.Aurora };
        Grid.SetRowSpan(glow, 2);
        page.Children.Add(glow);
        page.Children.Add(header);
        Grid.SetRow(sheet, 1);
        page.Children.Add(sheet);

        void Paint()
        {
            body.Children.Clear();
            ViewModel.WantsContextDetail = false;
            if (section is null)
            {
                heading.Text = Loc.T("chat.chat_settings");
                PaintMenu(body, next =>
                {
                    section = next;
                    Paint();
                    scroll.ChangeView(null, 0, null, disableAnimation: true);
                });
                return;
            }
            var title = SectionTitle(section);
            heading.Text = title;
            switch (section)
            {
                case "status": StatusAndContext(body, Paint, CurrentStatusPanel); break;
                case "tools": ToolsPanel(body); break;
                case "sessions": SessionPanel(body); break;
                case "look": TextThemePanel(body, Changed); break;
                case "character": CharacterPanel(body, Changed); break;
                case "background": BackgroundPanel(body, Changed); break;
                // The list of rows has the delete button already.
                default: InfoPanel(body, withDelete: false); break;
            }
            // The page already says its name: the part's own heading of the same words would say it twice.
            if (body.Children.OfType<TextBlock>().FirstOrDefault(block => block.Text == title) is { } again) body.Children.Remove(again);
        }

        void Changed()
        {
            app!.LookChanged();
            Paint();
        }

        void StageChanged() => DispatcherQueue.TryEnqueue(() =>
        {
            if (settingsPage is null) return;
            // A full repaint would drop the status box the person is writing in.
            if (section == "status" && statusBoxes.Count > 0) SyncStatusBoxes();
            else if (section is not null) Paint();
        });
        void ThreeDChanged() => DispatcherQueue.TryEnqueue(() => { if (settingsPage is not null && section == "character") Paint(); });
        void ChatChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ChatViewModel.ChatId) && ViewModel.ChatId != chatId) DispatcherQueue.TryEnqueue(CloseSettings);
            if (args.PropertyName == nameof(ChatViewModel.ContextDetail)) DispatcherQueue.TryEnqueue(() => { if (settingsPage is not null && section == "status" && statusHalf == "context") Paint(); });
        }

        settingsBack = () =>
        {
            if (section is null)
            {
                CloseSettings();
                return;
            }
            section = null;
            Paint();
        };
        settingsClose = () =>
        {
            if (settingsPage is null) return;
            ViewModel.WantsContextDetail = false;
            root.Children.Remove(settingsPage);
            settingsPage = null;
            settingsBack = null;
            settingsClose = null;
            railPeek = null;
            railRepaint = null;
            if (stage is not null) stage.Changed -= StageChanged;
            if (stageView is not null) stageView.ThreeDChanged -= ThreeDChanged;
            ViewModel.PropertyChanged -= ChatChanged;
        };
        back.Click += (_, _) => settingsBack?.Invoke();
        page.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape) return;
            args.Handled = true;
            settingsBack?.Invoke();
        };

        settingsPage = page;
        railRepaint = Paint;
        // The page fades while a position slider is held, so the character can be seen (as the panel does).
        railPeek = peek => page.Opacity = peek ? 0.16 : 1;
        if (stage is not null) stage.Changed += StageChanged;
        if (stageView is not null) stageView.ThreeDChanged += ThreeDChanged;
        ViewModel.PropertyChanged += ChatChanged;

        Grid.SetRowSpan(page, Math.Max(1, root.RowDefinitions.Count));
        root.Children.Add(page);
        Paint();
        back.Focus(FocusState.Programmatic);
    }

    private static string SectionTitle(string section) => section switch
    {
        "status" => Loc.T("chat.status_and_context"),
        "tools" => Loc.T("tools.title"),
        "sessions" => Loc.T("chat.session_section"),
        "look" => Loc.T("chat.look"),
        "character" => Loc.T("chat.character"),
        "background" => Loc.T("chat.this_chats_background"),
        _ => Loc.T("chat.info_settings"),
    };

    /// <summary>The list of rows, and the chat's delete button at the bottom.</summary>
    private void PaintMenu(StackPanel body, Action<string> open)
    {
        var sections = new List<string>();
        sections.Add("status");
        sections.Add("sessions");
        sections.Add("tools");
        sections.Add("look");
        if (DirectAgent() is not null) sections.Add("character");
        sections.Add("background");
        sections.Add("info");

        var list = new StackPanel();
        foreach (var key in sections)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = SectionTitle(key), FontSize = 15, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var chevron = new FontIcon { Glyph = Ui.GlyphNext, FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 1);
            row.Children.Add(chevron);
            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 13, 6, 13),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(10),
            };
            AutomationProperties.SetAutomationId(button, $"rail-{key}");
            AutomationProperties.SetName(button, SectionTitle(key));
            var target = key;
            button.Click += (_, _) => open(target);
            list.Children.Add(button);
            list.Children.Add(new Border { Height = 1, Background = Theme.Brush("Line"), Margin = new Thickness(6, 0, 6, 0) });
        }
        body.Children.Add(list);

        var delete = Ui.Button(Loc.T("chat.delete_chat"), () => _ = DeleteChat(), id: "rail-delete");
        delete.HorizontalAlignment = HorizontalAlignment.Stretch;
        delete.Margin = new Thickness(0, 18, 0, 0);
        delete.Padding = new Thickness(0, 10, 0, 10);
        delete.Foreground = Theme.Brush("Bad");
        body.Children.Add(delete);
    }
}
