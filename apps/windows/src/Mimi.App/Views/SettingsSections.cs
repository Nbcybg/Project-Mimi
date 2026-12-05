using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;

namespace Mimi.App.Views;

/// <summary>
/// The native parts of Settings that are not lists on the server: the account card (โปรไฟล์ของฉัน → บัญชี)
/// and the look of the app (หน้าตา) — as the web's settings page words them.
/// </summary>
internal static class SettingsSections
{
    public static FrameworkElement Account(App app)
    {
        var where = Ui.Hint("");
        var card = Ui.Card(
            Ui.Section(Loc.T("settings.account")),
            where,
            Ui.Hint(Loc.T("settings.signing_out_on_this_computer_you")),
            Ui.Row(8,
                Ui.Button(Loc.T("common.sign_out"), () => _ = app.SignOut("logout"), id: "SignOut"),
                Ui.Button(Loc.T("common.change_server"), () => _ = app.SignOut("server", then: "connect"), "ghost")));
        card.Loaded += (_, _) => where.Text = app.Session.Server is null ? "" :
            $"{app.Session.Server}{(app.Session.Username.Length > 0 ? $" · {app.Session.Username}" : " · core (token)")}";
        return card;
    }

    /// <summary>
    /// The language of the app (the web's settings → หน้าตาและภาษา): Thai or English, shared by the account's devices
    /// (<c>mimi.lang</c>). As on the web, only the texts that have a translation change; the rest stays Thai.
    /// </summary>
    private static FrameworkElement Language(App app)
    {
        return Ui.Card(
            Ui.Section(Loc.T("settings.language")),
            Ui.Hint(Loc.T("settings.the_language_of_the_apps_screens")),
            Ui.Seg<string>(Loc.Languages.Select(language => (language.Code, language.Name)).ToList(), Loc.Language, code =>
            {
                Loc.Set(code);
                app.Session.SetUi("mimi.lang", code);
            }, "language"),
            Ui.Hint(Loc.T("settings.applies_to_translated_text_on_pages")));
    }

    public static FrameworkElement Appearance(App app)
    {
        var holder = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void Paint()
        {
            var config = app.Config;
            var panel = new StackPanel { Spacing = 14 };
            panel.Children.Add(Language(app));
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.app_theme")),
                Ui.Hint(Loc.T("settings.colours_of_the_whole_app_menus")),
                ThemeCards(app, Theme.Custom is not null ? "" : Theme.Current == "light" && app.ChatThemeOverride is null ? "light" : config.Theme),
                Ui.Hint(Loc.T("settings.this_theme_is_shared_by_every"))));
            panel.Children.Add(ThemeFiles(app, Paint));
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.chat_text_size")),
                Ui.Hint(Loc.T("settings.the_default_for_every_chat_each")),
                Ui.Seg<int>([(0, Loc.T("common.small")), (1, Loc.T("common.normal")), (2, Loc.T("common.large"))], config.TextSize, size =>
                {
                    config.TextSize = size;
                    app.SaveConfig();
                    app.LookChanged();
                }, "textsize")));
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.character_in_chat")),
                Ui.Hint(Loc.T("settings.a_character_picture_2d_or_a")),
                Ui.Seg<bool>([(true, Loc.T("common.show")), (false, Loc.T("common.hide"))], config.Character, on =>
                {
                    config.Character = on;
                    app.SaveConfig();
                    app.LookChanged();
                }, "character")));
            panel.Children.Add(Ui.Card(
                SharedToggle(app, "mimi.suggestReplies", Loc.T("settings.suggested_replies"), true)));
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.sound")),
                SharedToggle(app, "mimi.autoSpeak", Loc.T("settings.read_replies_aloud_automatically"), false),
                SharedToggle(app, "mimi.chatSound", Loc.T("settings.sounds_when_messages_are_sent_or"), true),
                SharedToggle(app, "mimi.notifySound", Loc.T("settings.notification_sound"), true)));
            holder.Content = panel;
        }
        Paint();
        holder.Loaded += (_, _) => Paint();
        Theme.Changed += Paint;
        // The server's answer (welcome/ui) can arrive after the panel was painted once at launch: repaint, or the
        // toggles keep showing their fallbacks and a change looks like it did not stick.
        app.Session.UiChanged += Paint;
        return holder;
    }

    /// <summary>The themes read from files: a button for each that works, the reason for each that does not.</summary>
    private static Border ThemeFiles(App app, Action repaint)
    {
        var folder = app.Themes();
        var list = new StackPanel { Spacing = 6 };
        foreach (var theme in folder.Themes)
        {
            var chosen = app.Config.Palette == theme.Id;
            var button = new ToggleButton
            {
                Content = $"{theme.Name} · {Loc.T(theme.Base == "light" ? "settings.theme_based_on_light" : "settings.theme_based_on_dark")}",
                IsChecked = chosen,
                Style = Ui.Style("MimiPill"),
            };
            button.Click += (_, _) =>
            {
                app.SetPalette(theme);
                repaint();
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, $"themefile-{theme.Id}");
            list.Children.Add(button);
        }
        if (folder.Themes.Count == 0) list.Children.Add(Ui.Hint(Loc.T("settings.theme_files_none"), "Faint"));
        if (app.Config.Palette.Length > 0 && folder.Themes.All(theme => theme.Id != app.Config.Palette))
        {
            list.Children.Add(Ui.Hint(Loc.T("settings.theme_missing", ("id", app.Config.Palette)), "Warn"));
        }
        foreach (var refused in folder.Rejected)
        {
            list.Children.Add(Ui.Hint(Loc.T("settings.theme_rejected", ("file", refused.File), ("reason", refused.Reason)), "Warn"));
        }
        var problem = Ui.Hint("", "Bad");
        var buttons = Ui.Row(6,
            Ui.Button(Loc.T("settings.theme_open_folder"), () =>
            {
                try
                {
                    app.OpenThemesFolder();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    problem.Text = Loc.T("settings.theme_folder_failed", ("message", error.Message));
                }
            }, "ghost", "themes-folder"),
            Ui.Button(Loc.T("settings.theme_reload"), () =>
            {
                app.ReloadThemes();
                repaint();
            }, "ghost", "themes-reload"));
        return Ui.Card(Ui.Section(Loc.T("settings.theme_files")), Ui.Hint(Loc.T("settings.theme_files_hint")), list, buttons, problem);
    }

    /// <summary>The web's two theme cards: a swatch, the name and what it is for.</summary>
    private static FrameworkElement ThemeCards(App app, string current)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // The web's cards (app.css .themecard): a 135° gradient with "Aa" on it, the name, what it is like.
        var choices = new[]
        {
            ("light", Loc.T("common.light"), Loc.T("settings.bright_white_with_soft_colour"), ("#ffffff", "#d6e6ff", "#2459e8"), "#11131c"),
            ("dark", Loc.T("common.dark"), Loc.T("settings.deep_navy_and_vivid_blue"), ("#070b1c", "#1f3270", "#2563eb"), "#ffffff"),
        };
        for (var i = 0; i < choices.Length; i++)
        {
            var (value, label, note, stops, aa) = choices[i];
            var swatch = new Grid { Height = 58, CornerRadius = new CornerRadius(9) };
            swatch.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(31, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Theme.Parse(stops.Item1)!.Value, Offset = 0 },
                        new GradientStop { Color = Theme.Parse(stops.Item2)!.Value, Offset = 0.52 },
                        new GradientStop { Color = Theme.Parse(stops.Item3)!.Value, Offset = 1 },
                    },
                },
            });
            swatch.Children.Add(new TextBlock
            {
                Text = "Aa",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Theme.Parse(aa)!.Value),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10, 0, 0, 8),
            });
            var body = new StackPanel { Spacing = 5 };
            body.Children.Add(swatch);
            body.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.Brush("Ink") });
            body.Children.Add(new TextBlock { Text = note, FontSize = 11.5, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
            var card = new Button
            {
                Content = body,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7),
                CornerRadius = new CornerRadius(13),
                Background = Theme.Brush("Bg"),
                BorderBrush = value == current ? Theme.Brush("Accent") : Theme.Brush("Line"),
                BorderThickness = new Thickness(value == current ? 2 : 1),
            };
            card.Click += (_, _) => app.SetAppTheme(value);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(card, $"theme-{value}");
            Grid.SetColumn(card, i);
            grid.Children.Add(card);
        }
        return grid;
    }

    /// <summary>Credits, as the web's settings page lists them; <paramref name="server"/> is the connected server's /health.</summary>
    public static FrameworkElement Credits(Mimi.Core.Protocol.Health? server = null)
    {
        var license = new StackPanel { Spacing = 2 };
        license.Children.Add(Ui.Hint(Loc.T("settings.2026_noobcyborg_studio_agpl_3_0")));
        if (server?.SourceLink is { } source)
        {
            license.Children.Add(new HyperlinkButton { Content = Loc.T("settings.source_of_the_server_in_use", ("version", server.Version)), NavigateUri = source, Padding = new Thickness(0), FontSize = 12 });
        }
        var link = new HyperlinkButton
        {
            Content = "github.com/Nbcybg/Project-Mimi",
            NavigateUri = new Uri("https://github.com/Nbcybg/Project-Mimi"),
            Padding = new Thickness(0),
            FontSize = 12,
        };
        return Ui.Card(
            Ui.Section(Loc.T("common.credits")),
            Ui.Hint(Loc.T("settings.mimi_uses_other_peoples_models_pictures")),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_coding"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "DeepSeek · Claude · MiMo", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_sound"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "ElevenLabs", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_image"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "Anima · Krea 2", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_built_with"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "Node.js · TypeScript · .NET 10 · WinUI 3 / Windows App SDK · SQLite · Three.js + VRM · Vercel AI SDK · Zod", FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, MaxWidth = 260 }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_project"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, link),
            license);
    }

    /// <summary>Credits in a window of their own (the web's creditsDialog), from the button at the head of Settings.</summary>
    public static async Task ShowCredits(App app)
    {
        if (app.DialogRoot is null) return;
        Mimi.Core.Protocol.Health? server = null;
        if (app.Session.Server is { Length: > 0 } address)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                server = await app.Session.Api.Health(address, limit.Token);
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or Mimi.Core.Net.MimiHttpException or UriFormatException)
            {
                // Offline: the credits still open, without the link to the running source.
            }
        }
        if (app.DialogRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = root,
            RequestedTheme = Theme.Element,
            Content = new ScrollViewer { Content = Credits(server), MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = Loc.T("common.close"),
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// Google, Microsoft, mail and the search keys are set in one place, the Hub's accounts (several at once);
    /// the settings only point there, as the web's do.
    /// </summary>
    public static FrameworkElement HubShortcut(App app)
    {
        var list = new StackPanel { Spacing = 3 };
        void Paint()
        {
            list.Children.Clear();
            foreach (var (id, label) in app.ConnectorLookups.Get("connectors").Take(10))
            {
                var used = app.ConnectorLookups.Get($"connections:{id}").Count > 0;
                list.Children.Add(new TextBlock
                {
                    Text = $"{label} — {(used ? Loc.T("common.connected") : Loc.T("manage.not_connected"))}",
                    FontSize = 12,
                    Foreground = Theme.Brush(used ? "Ok" : "Muted"),
                    TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis,
                });
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Hint(Loc.T("flow.no_connector_installed_yet")));
        }
        Paint();
        app.ConnectorLookups.Changed += Paint;
        return new StackPanel { Spacing = 10, Children =
        {
            Ui.Card(
                Ui.Section(Loc.T("settings.accounts_and_outside_service_keys")),
                Ui.Hint(Loc.T("settings.gmail_outlook_calendars_search_keys_and")),
                Ui.Button(Loc.T("settings.go_to_hub_accounts"), () => app.ShowHub("accounts"), "ghost", "goto-hub-accounts")),
            Ui.Card(Ui.Section(Loc.T("settings.connectors_in_use")), list),
        } };
    }

    /// <summary>A switch for a screen setting shared by the account's devices (ui-set, "1"/"0").</summary>
    private static ToggleSwitch SharedToggle(App app, string key, string label, bool fallback)
    {
        var value = app.Session.UiValue(key);
        var toggle = new ToggleSwitch { Header = label, IsOn = value is null ? fallback : value == "1" };
        toggle.Toggled += (_, _) => app.Session.SetUi(key, toggle.IsOn ? "1" : "0");
        return toggle;
    }
}
