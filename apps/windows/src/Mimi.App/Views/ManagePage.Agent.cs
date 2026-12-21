using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core.Hub;
using Windows.Storage;
using Windows.Storage.Pickers;
using Mimi.Core;

namespace Mimi.App.Views;

/// <summary>
/// The parts of the web's agent form that are not plain fields (app.js renderAgents): the avatar and
/// portrait pictures with their previews, the emoji sprite editor, and the per-tool permission matrix.
/// </summary>
public sealed partial class ManagePage
{
    private static readonly string[] QuickEmoji = ["😊", "😄", "😂", "🥰", "😍", "😉", "😳", "😮", "🤔", "😅", "😢", "😭", "😠", "😴", "🥺", "❤️"];

    // ---------- ชื่อของ agent (งาน 4) ----------

    /// <summary>
    /// ชื่อที่แสดง (พิมพ์ภาษาอะไรก็ได้) กับชื่อภายในที่อ่านอย่างเดียว — สร้างจากชื่อที่แสดงให้เองระหว่างพิมพ์ (agent ใหม่)
    /// หรือกด "สร้างใหม่จากชื่อ" (agent เดิม) ชื่อภายในเป็น slug ตามรูปแบบไฟล์ของ core จึงแปลงให้ที่นี่ ไม่แก้ regex ฝั่งเซิร์ฟเวอร์
    /// </summary>
    private FrameworkElement AgentNames(EntityList list, JsonObject agent, string? self)
    {
        HashSet<string> Taken() => list.Rows.Select(row => row.Id).Where(id => id != self).Append("overseer").ToHashSet();
        // ยังไม่มีชื่อภายใน (agent ใหม่) = ชื่อภายในตามชื่อที่แสดงไปเรื่อย ๆ จนกว่าจะกดสร้างเอง (agent เดิมไม่แตะชื่อภายในจนกว่าจะขอ)
        var auto = agent.Str("name").Length == 0;
        var shown = new TextBox { Text = agent.Str("displayName"), PlaceholderText = Loc.T("page.e_g_coffee_shop_assistant") };
        AutomationProperties.SetAutomationId(shown, "AgentDisplayName");
        var slug = new TextBlock { FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        void PaintSlug() => slug.Text = agent.Str("name") is { Length: > 0 } name ? Loc.T("common.internal_name", ("name", name)) : Loc.T("page.internal_name_created_from_the_display");
        shown.TextChanged += (_, _) =>
        {
            agent["displayName"] = shown.Text;
            if (auto) agent["name"] = AgentSlug.Slug(shown.Text.Trim(), "");
            PaintSlug();
        };
        PaintSlug();
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = Loc.T("common.display_name"), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInk2Brush") });
        body.Children.Add(shown);
        body.Children.Add(slug);
        body.Children.Add(Ui.Button(Loc.T("page.create_again_from_the_name"), () =>
        {
            auto = false;
            var keep = agent.Str("name");
            agent["name"] = AgentSlug.Unique(AgentSlug.Slug(shown.Text.Trim(), keep is { Length: > 0 } ? keep : "agent"), Taken());
            PaintSlug();
        }, "", "AgentSlugNew"));
        return new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Child = body,
        };
    }

    private FrameworkElement AgentExtras(EntityList list, JsonObject agent)
    {
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(AgentPictures(list, agent));
        stack.Children.Add(AgentSprites(list, agent));
        stack.Children.Add(AgentTools(agent));
        stack.Children.Add(AgentWorkflows(agent));
        stack.Children.Add(AgentPermissions(agent));
        stack.Children.Add(AgentPromptPreview(agent));
        return stack;
    }

    private sealed record ToolOption(string Name, string Label, bool Quick);

    /// <summary>
    /// Repaints a form card when the lists change, but only while it is on screen and once for a burst of frames (opening
    /// a form asks the core for six lists, and each answer says "changed"). A card that was closed stops listening on its own.
    /// </summary>
    private void KeepFresh(FrameworkElement card, Action paint)
    {
        var queued = false;
        void OnChanged()
        {
            if (queued) return;
            queued = true;
            card.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                queued = false;
                if (card.IsLoaded) paint();
            });
        }
        card.Loaded += (_, _) =>
        {
            lookups.Changed -= OnChanged;
            lookups.Changed += OnChanged;
        };
        card.Unloaded += (_, _) => lookups.Changed -= OnChanged;
    }

    // ---------- tools / Quick Work ----------

    private FrameworkElement AgentTools(JsonObject agent)
    {
        var name = agent.Str("name");
        var selected = new SortedSet<string>(StringComparer.Ordinal);
        if (agent["tools"] is JsonArray tools)
        {
            foreach (var tool in tools)
            {
                if (tool is JsonValue value && value.TryGetValue<string>(out var toolName) && toolName.Length > 0) selected.Add(toolName);
            }
        }
        var card = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 12),
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Section(Loc.T("page.tools_quick_work")));
        body.Children.Add(Ui.Hint(Loc.T("page.quick_work_entries_are_presets_from")));
        var lazy = new ToggleSwitch
        {
            Header = Loc.T("page.lazy_tools"),
            IsOn = agent["lazyTools"] is JsonValue lazyValue && lazyValue.TryGetValue<bool>(out var lazyOn) && lazyOn,
            OnContent = Loc.T("common.on"),
            OffContent = Loc.T("common.off"),
        };
        lazy.Toggled += (_, _) => agent["lazyTools"] = lazy.IsOn;
        body.Children.Add(lazy);
        body.Children.Add(Ui.Hint(Loc.T("page.on_send_only_tool_search_and")));
        body.Children.Add(AgentFolders(agent));
        var powers = new ToggleSwitch
        {
            Header = Loc.T("page.ai_overseer_level_powers_overseer_powers"),
            IsOn = agent["overseerPowers"] is JsonValue powersValue && powersValue.TryGetValue<bool>(out var powersOn) && powersOn,
            OnContent = Loc.T("common.on"),
            OffContent = Loc.T("common.off"),
        };
        // "ค้น/อ่านเว็บ" (WP5 5a): one switch for the web_search + web_fetch pair. The core's
        // untrusted-content rule keeps them away from a shell, so the pair is locked (with the
        // reason spelled out) while run_shell or the overseer powers are on.
        var web = new ToggleSwitch
        {
            Header = Loc.T("page.web_tools"),
            IsOn = selected.Contains("web_search") && selected.Contains("web_fetch"),
            OnContent = Loc.T("common.on"),
            OffContent = Loc.T("common.off"),
        };
        var webHint = Ui.Hint(Loc.T("page.web_tools_hint"));
        void PaintWeb()
        {
            var locked = selected.Contains("run_shell") || powers.IsOn;
            web.IsEnabled = !locked;
            webHint.Text = Loc.T(locked ? "page.web_tools_locked" : "page.web_tools_hint");
        }
        // Off is said out loud: a missing key means "keep what the server has".
        powers.Toggled += (_, _) => { agent["overseerPowers"] = powers.IsOn; PaintWeb(); };
        body.Children.Add(powers);
        body.Children.Add(Ui.Hint(Loc.T("page.on_this_agent_gets_the_overseers")));
        web.Toggled += (_, _) =>
        {
            if (web.IsOn)
            {
                selected.Add("web_search");
                selected.Add("web_fetch");
            }
            else
            {
                selected.Remove("web_search");
                selected.Remove("web_fetch");
            }
            Store();
        };
        body.Children.Add(web);
        body.Children.Add(webHint);
        var search = new TextBox { PlaceholderText = Loc.T("page.filter_by_tool_name"), FontSize = 12 };
        body.Children.Add(search);
        // The core offers hundreds of tools: the repeater makes only the rows on screen (a StackPanel of CheckBoxes made them all,
        // each time the lists changed — the form took seconds to open and slower every time).
        var list = new ItemsRepeater
        {
            Layout = new StackLayout { Spacing = 2 },
            ItemTemplate = new RowFactory(item =>
            {
                var option = (ToolOption)item;
                var check = new CheckBox { Content = option.Quick ? $"⚡ {option.Label}" : option.Label, IsChecked = selected.Contains(option.Name), FontSize = 12, MinHeight = 0 };
                // Click, not Checked: setting IsChecked while the row is made must not write the agent.
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) selected.Add(option.Name);
                    else selected.Remove(option.Name);
                    Store();
                    PaintWeb();
                };
                return check;
            }),
        };
        var none = Ui.Hint(Loc.T("page.no_tool_matches_the_search"));
        var scroller = new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(scroller);
        body.Children.Add(none);

        void Store()
        {
            agent["tools"] = new JsonArray(selected.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        }
        void Paint()
        {
            var presets = lookups.Get("presets");
            var tools = lookups.Get("tools");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var available = new List<ToolOption>();
            foreach (var entry in presets) if (seen.Add(entry.Value)) available.Add(new ToolOption(entry.Value, entry.Label, true));
            foreach (var entry in tools) if (seen.Add(entry.Value)) available.Add(new ToolOption(entry.Value, entry.Label, false));
            foreach (var value in selected) if (seen.Add(value)) available.Add(new ToolOption(value, value, false));
            var query = search.Text.Trim().ToLowerInvariant();
            var shown = available
                .Where(option => query.Length == 0 || option.Name.ToLowerInvariant().Contains(query) || option.Label.ToLowerInvariant().Contains(query))
                .OrderByDescending(option => option.Quick).ThenBy(option => option.Name, StringComparer.Ordinal)
                .ToList();
            list.ItemsSource = shown;
            none.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Paint();
        Paint();
        PaintWeb();
        KeepFresh(card, Paint);
        card.Child = body;
        return card;
    }

    // ---------- workflows ----------

    private FrameworkElement AgentWorkflows(JsonObject agent)
    {
        var name = agent.Str("name");
        var card = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 12),
        };
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Ui.Section(Loc.T("page.this_agents_workflows")));
        var list = new StackPanel { Spacing = 3 };
        void Paint()
        {
            list.Children.Clear();
            var flows = lookups.Items("workflows").Where(entry => entry.S("agent") == name).ToList();
            if (flows.Count == 0) list.Children.Add(Ui.Hint(Loc.T("page.this_agent_has_no_workflows_yet")));
            foreach (var flow in flows)
            {
                var title = flow.S("title") is { Length: > 0 } shown ? shown : flow.S("name");
                var row = new Button
                {
                    Content = $"{(flow.B("enabled") ? "●" : "○")} {title}",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontSize = 12,
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                };
                row.Click += (_, _) => App.Instance?.ShowManage(Page.Workflows);
                list.Children.Add(row);
            }
        }
        Paint();
        KeepFresh(card, Paint);
        body.Children.Add(list);
        body.Children.Add(Ui.Button(Loc.T("page.open_the_workflow_page"), () => App.Instance?.ShowManage(Page.Workflows), "ghost"));
        card.Child = body;
        return card;
    }

    // ---------- what the user's profile gives this agent's prompt ----------

    private FrameworkElement AgentPromptPreview(JsonObject agent)
    {
        var name = agent.Str("name");
        var card = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 12),
        };
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Ui.Section(Loc.T("page.user_details_the_agent_sees")));
        body.Children.Add(Ui.Hint(Loc.T("page.from_settings_my_profile_filled_into")));
        var preview = Ui.Mono(Loc.T("page.loading"));
        body.Children.Add(preview);
        void Paint()
        {
            var profile = lookups.Profile;
            if (profile.ValueKind != JsonValueKind.Object)
            {
                preview.Text = Loc.T("page.loading");
                return;
            }
            var lines = new List<string>();
            foreach (var field in profile.A("fields"))
            {
                var value = field.S("value").Trim();
                if (value.Length == 0) continue;
                var visible = field.At("visibleTo") switch
                {
                    { ValueKind: JsonValueKind.String } text => text.GetString() == "*",
                    { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().Any(entry => entry.GetString() == name),
                    _ => true,
                };
                if (!visible) continue;
                var label = field.S("label") is { Length: > 0 } labelText ? labelText : field.S("key");
                lines.Add($"- {label} ({field.S("key")}): {value.Replace("\r", " ").Replace("\n", " / ")}");
            }
            preview.Text = lines.Count > 0 ? string.Join("\n", lines) : Loc.T("page.this_agent_sees_no_user_details");
        }
        Paint();
        KeepFresh(card, Paint);
        card.Child = body;
        return card;
    }

    // ---------- avatar / portrait ----------

    private FrameworkElement AgentPictures(EntityList list, JsonObject agent)
    {
        var name = agent.Str("name");
        var card = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 12),
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Section(Loc.T("page.the_agents_pictures")));
        body.Children.Add(Ui.Hint(Loc.T("page.the_profile_picture_is_used_in")));
        var pictures = new WrapPanel { HorizontalSpacing = 12, VerticalSpacing = 12 };
        pictures.Children.Add(PictureCard(list, agent, "avatar", Loc.T("page.profile_picture_avatar"), 140, 140, Stretch.UniformToFill));
        pictures.Children.Add(PictureCard(list, agent, "portrait", Loc.T("page.full_body_picture_portrait"), 140, 200, Stretch.Uniform));
        body.Children.Add(pictures);
        body.Children.Add(Ui.Hint(Loc.T("page.png_jpeg_webp_or_gif_8")));
        AutomationProperties.SetAutomationId(card, "agent-pictures");
        card.Child = body;
        return card;
    }

    private FrameworkElement PictureCard(EntityList list, JsonObject agent, string slot, string label, double width, double height, Stretch stretch)
    {
        var name = agent.Str("name");
        var e = Uri.EscapeDataString(name);
        var image = new Image { Stretch = stretch, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var empty = new TextBlock { Text = Loc.T("common.no_picture_yet"), FontSize = 12, Foreground = Brush("MimiFaintBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var frame = new Grid { Width = width, Height = height };
        frame.Children.Add(image);
        frame.Children.Add(empty);
        var frameBorder = new Border { Background = Brush("MimiRaisedBrush"), CornerRadius = new CornerRadius(10), Child = frame };
        var status = new TextBlock { FontSize = 11, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap };
        var buttons = new WrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4 };
        var choose = new Button { Content = Loc.T("page.choose_picture"), FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
        var remove = new Button { Content = Loc.T("common.delete"), FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
        buttons.Children.Add(choose);
        buttons.Children.Add(remove);
        var card = new StackPanel { Width = width, Spacing = 5 };
        card.Children.Add(frameBorder);
        card.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("MimiInk2Brush"), TextWrapping = TextWrapping.Wrap });
        card.Children.Add(buttons);
        card.Children.Add(status);

        async void Load()
        {
            var stamp = agent.Str(slot);
            image.Source = null;
            if (stamp.Length == 0)
            {
                empty.Visibility = Visibility.Visible;
                remove.IsEnabled = false;
                return;
            }
            empty.Visibility = Visibility.Collapsed;
            remove.IsEnabled = true;
            var bitmap = await (App.Instance?.Images.Get($"/api/agent-image/{e}/{slot}?v={Uri.EscapeDataString(stamp)}", 256) ?? Task.FromResult<BitmapImage?>(null));
            if (bitmap is not null) image.Source = bitmap;
            else empty.Visibility = Visibility.Visible;
        }

        choose.Click += async (_, _) =>
        {
            var file = await PickImage();
            if (file is null) return;
            choose.IsEnabled = false;
            status.Foreground = Brush("MimiMutedBrush");
            status.Text = Loc.T("page.uploading");
            try
            {
                await using var stream = await file.OpenStreamForReadAsync();
                var type = string.IsNullOrEmpty(file.ContentType) ? "image/png" : file.ContentType;
                await session.Api.SendBody(HttpMethod.Post, $"/api/agent-image/{e}/{slot}", stream, type);
                agent[slot] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                status.Text = Loc.T("page.uploaded");
                Load();
                list.Refresh();
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException)
            {
                status.Foreground = Brush("MimiBadBrush");
                status.Text = Loc.T("common.upload_failed", ("message", error.Message));
            }
            finally
            {
                choose.IsEnabled = true;
            }
        };
        remove.Click += async (_, _) =>
        {
            if (agent.Str(slot).Length == 0) return;
            remove.IsEnabled = false;
            status.Foreground = Brush("MimiMutedBrush");
            status.Text = Loc.T("page.deleting");
            try
            {
                await session.Api.SendBody(HttpMethod.Delete, $"/api/agent-image/{e}/{slot}");
                agent[slot] = "";
                status.Text = Loc.T("page.deleted");
                Load();
                list.Refresh();
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
            {
                status.Foreground = Brush("MimiBadBrush");
                status.Text = Loc.T("page.delete_failed", ("message", error.Message));
            }
            finally
            {
                remove.IsEnabled = true;
            }
        };

        Load();
        return card;
    }

    // ---------- emoji sprites ----------

    private FrameworkElement AgentSprites(EntityList list, JsonObject agent)
    {
        var name = agent.Str("name");
        var e = Uri.EscapeDataString(name);
        var known = agent["sprites"] is JsonObject sprites ? (JsonObject)sprites.DeepClone() : new JsonObject();
        var card = new Border
        {
            Background = Brush("MimiPanelBrush"),
            BorderBrush = Brush("MimiLineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 12),
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Section(Loc.T("page.emoji_pictures_sprite")));
        body.Children.Add(Ui.Hint(Loc.T("page.when_the_agent_sends_an_emoji")));
        var grid = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 8 };
        var status = new TextBlock { FontSize = 11, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap };

        void Paint()
        {
            grid.Children.Clear();
            var keys = known.Select(entry => entry.Key).OrderBy(key => key, StringComparer.Ordinal).ToList();
            if (keys.Count == 0)
            {
                grid.Children.Add(Ui.Hint(Loc.T("page.no_emoji_pictures_yet")));
                return;
            }
            foreach (var key in keys)
            {
                var image = new Image { Stretch = Stretch.UniformToFill };
                var frame = new Border { Width = 72, Height = 72, Background = Brush("MimiRaisedBrush"), CornerRadius = new CornerRadius(8), Child = image };
                var stamp = known[key] is JsonValue value && value.TryGetValue<string>(out var version) ? version : "";
                _ = LoadSprite(image, $"/api/sprite/agent/{e}/{key}?v={Uri.EscapeDataString(stamp)}");
                var tile = new StackPanel { Width = 80, Spacing = 2 };
                tile.Children.Add(frame);
                tile.Children.Add(new TextBlock { Text = StageData.EmojiOf(key), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center });
                var remove = Ui.IconButton(Ui.GlyphCancel, async () =>
                {
                    try
                    {
                        await session.Api.SendBody(HttpMethod.Delete, $"/api/sprite/agent/{e}/{key}");
                        known.Remove(key);
                        agent["sprites"] = known.DeepClone();
                        status.Text = Loc.T("page.deleted");
                        Paint();
                        list.Refresh();
                    }
                    catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
                    {
                        status.Foreground = Brush("MimiBadBrush");
                        status.Text = Loc.T("page.delete_failed", ("message", error.Message));
                    }
                }, Loc.T("page.delete_this_picture"), Loc.T("page.delete_this_picture"), size: 30);
                remove.HorizontalAlignment = HorizontalAlignment.Center;
                tile.Children.Add(remove);
                grid.Children.Add(tile);
            }
        }

        Paint();
        body.Children.Add(grid);

        var emoji = new TextBox { PlaceholderText = Loc.T("page.type_or_paste_an_emoji_e"), Width = 190 };
        var quick = new WrapPanel { HorizontalSpacing = 2, VerticalSpacing = 2 };
        foreach (var item in QuickEmoji)
        {
            var button = new Button { Content = item, FontSize = 16, MinHeight = 0, Padding = new Thickness(6, 2, 6, 2), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            button.Click += (_, _) => emoji.Text = item;
            quick.Children.Add(button);
        }
        var choose = new Button { Content = Loc.T("page.choose_a_picture_for_this_emoji"), FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
        choose.Click += async (_, _) =>
        {
            var key = StageData.LastEmojiKey(emoji.Text);
            if (key is null)
            {
                status.Foreground = Brush("MimiBadBrush");
                status.Text = Loc.T("page.enter_an_emoji_first");
                return;
            }
            var file = await PickImage();
            if (file is null) return;
            choose.IsEnabled = false;
            status.Foreground = Brush("MimiMutedBrush");
            status.Text = Loc.T("page.uploading");
            try
            {
                await using var stream = await file.OpenStreamForReadAsync();
                var type = string.IsNullOrEmpty(file.ContentType) ? "image/png" : file.ContentType;
                await session.Api.SendBody(HttpMethod.Post, $"/api/sprite/agent/{e}/{key}", stream, type);
                known[key] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                agent["sprites"] = known.DeepClone();
                status.Text = Loc.T("page.picture_added", ("emoji", StageData.EmojiOf(key)));
                Paint();
                list.Refresh();
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException)
            {
                status.Foreground = Brush("MimiBadBrush");
                status.Text = Loc.T("common.upload_failed", ("message", error.Message));
            }
            finally
            {
                choose.IsEnabled = true;
            }
        };
        var row = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
        row.Children.Add(emoji);
        row.Children.Add(choose);
        body.Children.Add(quick);
        body.Children.Add(row);
        body.Children.Add(status);
        AutomationProperties.SetAutomationId(card, "agent-sprites");
        card.Child = body;
        return card;
    }

    private async Task LoadSprite(Image image, string path)
    {
        var bitmap = await (App.Instance?.Images.Get(path, 256) ?? Task.FromResult<BitmapImage?>(null));
        if (bitmap is not null) image.Source = bitmap;
    }

    // ---------- per-tool permissions ----------

    private FrameworkElement AgentPermissions(JsonObject agent)
    {
        var permissions = agent["permissions"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (key, _) in permissions) names.Add(key);
        if (agent["tools"] is JsonArray tools)
        {
            foreach (var tool in tools)
            {
                if (tool is JsonValue value && value.TryGetValue<string>(out var name) && name.Length > 0) names.Add(name);
            }
        }
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Ui.Hint(Loc.T("page.per_tool_default_follow_the_risk")));
        if (names.Count == 0)
        {
            body.Children.Add(Ui.Hint(Loc.T("page.choose_tools_below_first_their")));
        }
        else
        {
            var filter = new TextBox { PlaceholderText = Loc.T("page.filter_tools"), FontSize = 12 };
            body.Children.Add(filter);
            // One ComboBox per tool, and an agent can hold hundreds: the repeater makes the ones in view.
            var rows = new ItemsRepeater
            {
                Layout = new StackLayout { Spacing = 4 },
                ItemTemplate = new RowFactory(item =>
                {
                    var name = (string)item;
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock { Text = name, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                    var select = new ComboBox { Width = 110, FontSize = 12 };
                    foreach (var choice in new[] { "default", "allow", "ask", "deny" }) select.Items.Add(choice);
                    var current = permissions[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
                    select.SelectedItem = current is "allow" or "ask" or "deny" ? current : "default";
                    select.SelectionChanged += (_, _) =>
                    {
                        if (select.SelectedItem is not string chosen) return;
                        if (chosen == "default") permissions.Remove(name);
                        else permissions[name] = chosen;
                        agent["permissions"] = permissions.DeepClone();
                    };
                    Grid.SetColumn(select, 1);
                    row.Children.Add(select);
                    return row;
                }),
            };
            body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            void Paint()
            {
                var query = filter.Text.Trim().ToLowerInvariant();
                rows.ItemsSource = names.Where(name => query.Length == 0 || name.ToLowerInvariant().Contains(query)).ToList();
            }
            filter.TextChanged += (_, _) => Paint();
            Paint();
        }
        var expander = new Expander
        {
            Header = Loc.T("page.per_tool_permissions_agent_permissions"),
            IsExpanded = false,
            Content = body,
        };
        AutomationProperties.SetAutomationId(expander, "agent-permissions");
        Motion.Accordion(expander);
        return expander;
    }

    private async Task<StorageFile?> PickImage()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }) picker.FileTypeFilter.Add(extension);
        return await picker.PickSingleFileAsync();
    }
}
