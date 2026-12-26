using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;
using Mimi.Core.Protocol;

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
            Ui.SectionWithHelp(Loc.T("settings.account"), Loc.T("settings.signing_out_on_this_computer_you"), topic: "settings"),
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
            Ui.SectionWithHelp(Loc.T("settings.language"), Loc.T("settings.the_language_of_the_apps_screens"), topic: "settings"),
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

    /// <summary>
    /// The graphics page (WP4 §7, game-style): one preset card row (ต่ำ/กลาง/สูง/กำหนดเอง) over the
    /// choices it bundles — 3D frame rate and drawing resolution, anti-aliasing, pause-when-unseen,
    /// WinUI animation, the breathing stage, the picture cache budget — plus this process's live
    /// RAM/GPU. Everything here is per machine (config.json, never synced); 2D/3D per chat stays on
    /// the chat. Any hand edit turns the preset into Custom.
    /// </summary>
    public static FrameworkElement Graphics(App app)
    {
        var holder = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        // Fresh on every Paint: re-adding a live element to a new panel during a Click throws.
        TextBlock? ramLine = null;
        TextBlock? gpuLine = null;
        AppUsage? usage = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? clock = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? settle = null;
        GpuProbe.Adapter? adapter = null;
        var adapterRead = false;

        static string Mb(double bytes) => Math.Round(bytes / (1024.0 * 1024)).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

        void RefreshLive()
        {
            try
            {
                if (usage is null || ramLine is null || gpuLine is null) return;
                var sample = usage.Take();
                ramLine.Text = Loc.T("settings.gfx_now_ram", ("private", Mb(sample.PrivateBytes)), ("working", Mb(sample.WorkingSetBytes)));
                gpuLine.Text = sample.Gpu3DPercent is { } percent
                    ? Loc.T("settings.gfx_now_gpu", ("percent", percent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)), ("memory", sample.GpuDedicatedBytes is { } bytes ? Mb(bytes) : "–"))
                    : Loc.T("settings.gfx_now_gpu", ("percent", "–"), ("memory", "–"));
            }
            catch (Exception)
            {
                // the counters refusing must not break the page
            }
        }

        void Paint()
        {
            var graphics = GraphicsSettings.Current;
            void Touch()
            {
                graphics.MarkCustom();
                app.SaveConfig();
                Paint();
            }
            ToggleSwitch Toggle(string header, bool value, bool enabled, Action<bool> set)
            {
                var toggle = new ToggleSwitch { Header = header, IsOn = value, IsEnabled = enabled, OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off") };
                toggle.Toggled += (_, _) => set(toggle.IsOn == true);
                return toggle;
            }

            var panel = new StackPanel { Spacing = 14 };

            // Presets as four cards (the theme cards' shape): the lit one is the current preset.
            var presets = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            presets.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presets.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var choices = new[]
            {
                (GraphicsPreset.Low, Loc.T("settings.gfx_preset_low"), Loc.T("settings.gfx_goal_low")),
                (GraphicsPreset.Medium, Loc.T("settings.gfx_preset_medium"), Loc.T("settings.gfx_goal_medium")),
                (GraphicsPreset.High, Loc.T("settings.gfx_preset_high"), Loc.T("settings.gfx_goal_high")),
                (GraphicsPreset.Custom, Loc.T("settings.gfx_preset_custom"), Loc.T("settings.gfx_goal_custom")),
            };
            for (var i = 0; i < choices.Length; i++)
            {
                var (preset, label, goal) = choices[i];
                // A row of its own for each pair, or the second pair is drawn over the first.
                if (i % 2 == 0) presets.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var body = new StackPanel { Spacing = 4 };
                body.Children.Add(new TextBlock { Text = label, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.Brush("Ink") });
                body.Children.Add(new TextBlock { Text = goal, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
                var lit = graphics.Preset == preset;
                var card = new Button
                {
                    Content = body,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    // Both cards of a row the same height, their words from the top.
                    VerticalAlignment = VerticalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Top,
                    Padding = new Thickness(12),
                    CornerRadius = new CornerRadius(13),
                    Background = Theme.Brush("Bg"),
                    BorderBrush = Theme.Brush(lit ? "Accent" : "Line"),
                    BorderThickness = new Thickness(lit ? 2 : 1),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(card, $"gfx-preset-{preset}");
                card.Click += (_, _) =>
                {
                    graphics.ApplyPreset(preset);
                    app.SaveConfig();
                    Paint();
                };
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                Motion.Lift(card);
                presets.Children.Add(card);
            }

            // What the chosen level really switches on, so "High" is more than a lit card.
            var active = new StackPanel { Spacing = 3 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(active, "GfxActive");
            active.Children.Add(Ui.Title(Loc.T("settings.gfx_active"), 13));
            foreach (var (on, words) in new[]
            {
                (graphics.MovingBackground, Loc.T("settings.gfx_moving")),
                (graphics.WinUiAnimations, Loc.T("settings.gfx_winui")),
                (graphics.RichMotion && graphics.WinUiAnimations, Loc.T("settings.gfx_rich")),
                (graphics.Antialias, Loc.T("settings.gfx_antialias")),
            })
            {
                active.Children.Add(Ui.Hint($"{(on ? "✓" : "—")}  {words}", on ? "Ink2" : "Faint"));
            }
            active.Children.Add(Ui.Hint("✓  " + Loc.T("settings.gfx_on_3d",
                ("fps", graphics.Fps3D == 0 ? Loc.T("settings.gfx_fps_unlimited") : graphics.Fps3D.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("scale", Math.Round(graphics.RenderScale * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture))), "Ink2"));
            panel.Children.Add(Ui.Card(
                Ui.SectionWithHelp(Loc.T("settings.graphics"), Loc.T("settings.graphics_hint"), topic: "settings"),
                presets,
                active,
                Ui.Hint(Loc.T("settings.gfx_2d3d_note"), "Faint")));

            // 3D: frame rate, drawing resolution, anti-aliasing.
            var fps = Ui.Seg<int>(GraphicsSettings.FpsChoices.Select(value => (value, value == 0 ? Loc.T("settings.gfx_fps_unlimited") : value.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList(), graphics.Fps3D, value =>
            {
                graphics.Fps3D = value;
                Touch();
            }, "gfx-fps");
            var scaleLabel = new TextBlock { Text = Loc.T("settings.gfx_scale_value", ("percent", Math.Round(graphics.RenderScale * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture))), FontSize = 13, Foreground = Theme.Brush("Ink2") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scaleLabel, "GfxScaleValue");
            var scale = new Slider
            {
                Minimum = 50,
                Maximum = 100,
                StepFrequency = 5,
                Value = graphics.RenderScale * 100,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scale, "GfxScale");
            scale.ValueChanged += (_, _) =>
            {
                graphics.RenderScale = scale.Value / 100;
                scaleLabel.Text = Loc.T("settings.gfx_scale_value", ("percent", Math.Round(scale.Value).ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
                // Settling, not every step of the drag, turns the preset into Custom.
                if (settle is not null) { settle.Stop(); settle.Start(); }
                else { graphics.MarkCustom(); app.SaveConfig(); }
            };
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.gfx_title_3d")),
                Ui.Field(Loc.T("settings.gfx_fps"), fps),
                Ui.Field(Loc.T("settings.gfx_scale"), Beside(scale, scaleLabel)),
                Toggle(Loc.T("settings.gfx_antialias"), graphics.Antialias, true, value =>
                {
                    graphics.Antialias = value;
                    Touch();
                })));

            // Motion and saving. Pause-when-unseen is forced on in Low/Medium (WP4 §7).
            var pauseForced = graphics.Preset is GraphicsPreset.Low or GraphicsPreset.Medium;
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.gfx_motion_title")),
                Toggle(Loc.T("settings.gfx_pause_hidden"), graphics.PauseWhenHidden || pauseForced, !pauseForced, value =>
                {
                    graphics.PauseWhenHidden = value;
                    Touch();
                }),
                Ui.Hint(Loc.T("settings.gfx_pause_hint"), "Faint"),
                Toggle(Loc.T("settings.gfx_winui"), graphics.WinUiAnimations, true, value =>
                {
                    graphics.WinUiAnimations = value;
                    Touch();
                }),
                Toggle(Loc.T("settings.gfx_moving"), graphics.MovingBackground, true, value =>
                {
                    graphics.MovingBackground = value;
                    Touch();
                }),
                Toggle(Loc.T("settings.gfx_rich"), graphics.RichMotion, graphics.WinUiAnimations, value =>
                {
                    graphics.RichMotion = value;
                    Touch();
                })));

            // The decoded-picture cache budget (its entries are sized when decoded, WP4 S2).
            var cacheChoices = new List<(long, string)> { (96 * GraphicsSettings.MB, "96 MB"), (150 * GraphicsSettings.MB, "150 MB"), (250 * GraphicsSettings.MB, "250 MB"), (400 * GraphicsSettings.MB, "400 MB") };
            if (cacheChoices.All(choice => choice.Item1 != graphics.ImageCacheBytes)) cacheChoices.Add((graphics.ImageCacheBytes, $"{Mb(graphics.ImageCacheBytes)} MB"));
            panel.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.gfx_cache_title")),
                Ui.Field(Loc.T("settings.gfx_cache"), Ui.Seg<long>(cacheChoices, graphics.ImageCacheBytes, value =>
                {
                    graphics.ImageCacheBytes = value;
                    Touch();
                }, "gfx-cache"))));

            // This app, right now.
            if (!adapterRead)
            {
                adapterRead = true;
                adapter = GpuProbe.Primary();
            }
            ramLine = new TextBlock { FontSize = 13, Foreground = Theme.Brush("Ink2"), TextWrapping = TextWrapping.Wrap };
            gpuLine = new TextBlock { FontSize = 13, Foreground = Theme.Brush("Ink2"), TextWrapping = TextWrapping.Wrap };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(ramLine, "GfxRam");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(gpuLine, "GfxGpu");
            var nowChildren = new List<UIElement> { Ui.Section(Loc.T("settings.gfx_now_title")) };
            if (adapter is not null)
            {
                nowChildren.Add(new TextBlock
                {
                    Text = Loc.T("settings.gfx_machine", ("gpu", $"{adapter.Name} · {Math.Round(adapter.VramBytes / 1048576.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture)} MB")),
                    FontSize = 12,
                    Foreground = Theme.Brush("Muted"),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            nowChildren.Add(ramLine);
            nowChildren.Add(gpuLine);
            nowChildren.Add(Ui.Hint(Loc.T("settings.gfx_now_note"), "Faint"));
            panel.Children.Add(Ui.Card(nowChildren.ToArray()));
            Motion.Stagger(panel);
            holder.Content = panel;
            RefreshLive();
        }

        Paint();
        holder.Loaded += (_, _) =>
        {
            Paint();
            if (holder.DispatcherQueue is { } queue)
            {
                usage ??= new AppUsage();
                clock ??= queue.CreateTimer();
                clock.Interval = TimeSpan.FromSeconds(2);
                clock.Tick -= OnClock;
                clock.Tick += OnClock;
                clock.Start();
                settle ??= queue.CreateTimer();
                settle.Interval = TimeSpan.FromMilliseconds(600);
                settle.IsRepeating = false;
                settle.Tick -= OnSettle;
                settle.Tick += OnSettle;
                RefreshLive();
            }
        };
        holder.Unloaded += (_, _) =>
        {
            clock?.Stop();
            settle?.Stop();
            usage?.Dispose();
            usage = null;
        };
        void OnClock(Microsoft.UI.Dispatching.DispatcherQueueTimer _, object __) => RefreshLive();
        void OnSettle(Microsoft.UI.Dispatching.DispatcherQueueTimer _, object __)
        {
            GraphicsSettings.Current.MarkCustom();
            app.SaveConfig();
            Paint();
        }
        Loc.Changed += () => holder.DispatcherQueue?.TryEnqueue(Paint);
        return holder;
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
            body.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap });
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
        var maps = new HyperlinkButton
        {
            Content = "© OpenStreetMap contributors (ODbL)",
            NavigateUri = new Uri("https://www.openstreetmap.org/copyright"),
            Padding = new Thickness(0),
            FontSize = 12,
        };
        return Ui.Card(
            Ui.Section(Loc.T("common.credits")),
            Ui.Hint(Loc.T("settings.mimi_uses_other_peoples_models_pictures")),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_coding"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "DeepSeek · Claude · MiMo", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_sound"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "ElevenLabs", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_image"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "Anima · Krea 2", FontSize = 12, Foreground = Theme.Brush("Muted") }),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_maps"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, maps),
            Ui.Row(6, new TextBlock { Text = Loc.T("settings.credit_built_with"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = Theme.Brush("Ink2") }, new TextBlock { Text = "Node.js · TypeScript · .NET 10 · WinUI 3 / Windows App SDK · SQLite · Three.js + VRM · Vercel AI SDK · Zod", FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, MaxWidth = 190 }),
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

    private static string ModeName(string mode) => mode switch
    {
        "plan" => Loc.T("workspace.mode_plan"),
        "manual" => Loc.T("workspace.mode_manual"),
        "auto" => Loc.T("workspace.mode_auto"),
        _ => Loc.T("workspace.mode_build"),
    };

    private static ComboBox Choice(IEnumerable<(string Value, string Label)> options, string current, double width, string id)
    {
        var box = new ComboBox { Width = width };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, id);
        foreach (var (value, label) in options)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            box.Items.Add(item);
            if (value == current) box.SelectedItem = item;
        }
        return box;
    }

    private static string Chosen(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    /// <summary>
    /// Coding work given by the chat: whether the chat may start it, the loosest mode it may use, and the favourite
    /// models it chooses from. Kept by the core, so it is saved with a button and not on every keystroke.
    /// </summary>
    public static FrameworkElement Coding(App app)
    {
        var holder = new StackPanel { Spacing = 10 };
        // What the card says under its button; kept here because each repaint makes a new line for it.
        var said = "";
        var dirty = false;
        CodingSettings? shown = null;

        void Paint()
        {
            // What the person is typing is never replaced by what arrives.
            if (dirty) return;
            var saved = CodingSettings.From(app.ConnectorLookups.Settings);
            if (saved is null) { holder.Children.Clear(); shown = null; return; }
            if (shown is not null && saved.ToChange().ToJsonString() == shown.ToChange().ToJsonString() && holder.Children.Count > 0) return;
            shown = saved;
            Build(saved);
        }

        void Build(CodingSettings saved)
        {
            holder.Children.Clear();
            var chat = new ToggleSwitch { Header = Loc.T("settings.coding_chat"), IsOn = saved.Chat, OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(chat, "CodingChat");
            var mode = Choice(CodingSettings.Modes.Select(value => (value, ModeName(value))), saved.MaxMode, 200, "CodingMaxMode");
            mode.Header = Loc.T("settings.coding_max_mode");
            var rows = new StackPanel { Spacing = 10 };
            var editors = new List<(Func<string> Model, ComboBox Effort, TextBox Note)>();
            var status = Ui.Hint(said);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(status, "CodingStatus");
            void Touched() { dirty = true; status.Text = Loc.T("settings.coding_unsaved"); }

            Button add = null!;
            void AddRow(FavouriteModel favourite)
            {
                // A model that was marked and is no longer offered shows by its ref, so saving does not drop it unseen.
                var picked = favourite.Model;
                var model = ModelList.Field(new ModelListOptions
                {
                    Lookups = () => app.ConnectorLookups,
                    Current = () => picked,
                    Pick = value =>
                    {
                        picked = value;
                        Touched();
                    },
                    Prefix = "Coding",
                    Presets = false,
                    Capability = "model",
                }, Loc.T("settings.coding_model"), "CodingModel", Loc.T("settings.coding_model"));
                model.MaxWidth = 640;
                var effort = Choice(CodingSettings.Efforts.Select(value => (value, value.Length == 0 ? Loc.T("workspace.effort_default") : value)), favourite.Effort, 130, "CodingEffort");
                var note = new TextBox { Text = favourite.Note, PlaceholderText = Loc.T("settings.coding_note"), MaxLength = CodingSettings.MaxNote, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(note, "CodingNote");
                (Func<string> Model, ComboBox Effort, TextBox Note) entry = (() => picked, effort, note);
                var row = new StackPanel { Spacing = 4 };
                var remove = Ui.Button(Loc.T("common.remove"), () =>
                {
                    editors.Remove(entry);
                    rows.Children.Remove(row);
                    add.IsEnabled = true;
                    Touched();
                }, "ghost", "CodingRemove");
                // Two lines: the window is narrow, and the button must stay on it.
                row.Children.Add(model);
                row.Children.Add(Ui.Row(6, effort, remove));
                row.Children.Add(note);
                effort.SelectionChanged += (_, _) => Touched();
                note.TextChanged += (_, _) => { if (note.Text != favourite.Note) Touched(); };
                editors.Add(entry);
                rows.Children.Add(row);
                add.IsEnabled = editors.Count < CodingSettings.MaxModels;
            }

            add = Ui.Button(Loc.T("settings.coding_add"), () => { AddRow(new FavouriteModel("", "", "")); Touched(); }, id: "CodingAdd");
            foreach (var favourite in saved.Models) AddRow(favourite);
            chat.Toggled += (_, _) => Touched();
            mode.SelectionChanged += (_, _) => Touched();

            Button save = null!;
            save = Ui.Button(Loc.T("common.save"), () => _ = Save(), "pri", "CodingSave");
            async Task Save()
            {
                var change = new CodingSettings(chat.IsOn, Chosen(mode), editors.Select(row => new FavouriteModel(row.Model(), Chosen(row.Effort), row.Note.Text)).ToList());
                status.Text = Loc.T("settings.coding_saving");
                save.IsEnabled = false;
                try
                {
                    var reply = await app.Session.Ask(ClientFrames.Json("settings-save", new JsonObject { ["coding"] = change.ToChange() }), "settings", "settings-save");
                    if (reply.S("type") == "error")
                    {
                        status.Text = reply.S("message");
                        return;
                    }
                    dirty = false;
                    shown = null;
                    status.Text = said = Loc.T("settings.coding_saved");
                    Paint();
                }
                catch (Exception error)
                {
                    status.Text = error.Message;
                }
                finally
                {
                    save.IsEnabled = true;
                }
            }

            holder.Children.Add(Ui.Card(
                Ui.Section(Loc.T("settings.coding_title")),
                Ui.Hint(Loc.T("settings.coding_hint")),
                chat,
                mode,
                Ui.Hint(Loc.T("settings.coding_max_mode_hint")),
                Ui.Title(Loc.T("settings.coding_favourites")),
                Ui.Hint(Loc.T("settings.coding_favourites_hint")),
                rows,
                add,
                Ui.Row(10, save, status)));
        }

        Paint();
        app.ConnectorLookups.Changed += () => holder.DispatcherQueue.TryEnqueue(Paint);
        holder.Loaded += (_, _) => Paint();
        return holder;
    }

    /// <summary>A slider that takes the width, its value after it (in a horizontal stack a slider shrinks to its thumb).</summary>
    private static Grid Beside(FrameworkElement wide, FrameworkElement narrow)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        narrow.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(narrow, 1);
        grid.Children.Add(wide);
        grid.Children.Add(narrow);
        return grid;
    }

    /// <summary>A switch for a screen setting shared by the account's devices (ui-set, "1"/"0").</summary>
    private static ToggleSwitch SharedToggle(App app, string key, string label, bool fallback)
    {
        var value = app.Session.UiValue(key);
        var toggle = new ToggleSwitch { Header = label, IsOn = value is null ? fallback : value == "1", OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off") };
        toggle.Toggled += (_, _) => app.Session.SetUi(key, toggle.IsOn ? "1" : "0");
        return toggle;
    }
}
