using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Protocol;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>
/// The chat zone's composer, like opencode's: the text box with a "+", the mode, the model and the effort on one line,
/// and under it the project, the git branch and the folder's path. With a session open they show and change that session's
/// mode, model and effort; with none, they are the choices a new session starts with (remembered), and Send starts one.
/// </summary>
internal sealed partial class Workspace
{
    private readonly Lookups? lookups;
    private readonly TextBox composer = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44, MaxHeight = 160, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), FontSize = 13.5 };
    private readonly TextBlock modeLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock modelProvider = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock modelSlash = new() { Text = "/", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock modelName = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock effortLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock projectLabel = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock branchLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse branchDot = new() { Width = 6, Height = 6, Fill = Theme.Brush("Ok"), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock pathLabel = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    private StackPanel? branchRow;
    private Flyout? modelFlyout;
    private Flyout? projectFlyout;
    private StackPanel modelList = new() { Spacing = 0 };
    private StackPanel projectList = new() { Spacing = 0 };
    private TextBox modelSearch = new();
    private TextBox projectSearch = new();
    private readonly HashSet<string> collapsedModelProviders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A plain button that shows a label and a small chevron, the way the composer's pickers look.</summary>
    private static Button Picker(UIElement content, string id, string tip, bool chevron = true)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { content } };
        if (chevron) row.Children.Add(new FontIcon { Glyph = "", FontSize = 9, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = row,
            Padding = new Thickness(8, 4, 8, 4),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, tip);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    private FrameworkElement ChatComposer()
    {
        composer.PlaceholderText = Loc.T("workspace.composer_placeholder");
        composer.Foreground = Theme.Brush("Ink");
        AutomationProperties.SetAutomationId(composer, "WorkspaceComposer");
        AutomationProperties.SetName(composer, Loc.T("workspace.composer_placeholder"));
        modeLabel.Foreground = Theme.Brush("Ink2");
        modelProvider.Foreground = Theme.Brush("Faint");
        modelName.Foreground = Theme.Brush("Ink");
        modelSlash.Foreground = Theme.Brush("Faint");
        effortLabel.Foreground = Theme.Brush("Ink2");
        projectLabel.Foreground = Theme.Brush("Ink");
        branchLabel.Foreground = Theme.Brush("Muted");
        pathLabel.Foreground = Theme.Brush("Faint");

        var attach = Picker(new FontIcon { Glyph = "", FontSize = 14, Foreground = Theme.Brush("Muted") }, "WorkspaceAttach", Loc.T("workspace.composer_attach"), chevron: false);
        attach.Click += (_, _) => _ = AttachFiles();
        var mode = Picker(modeLabel, "WorkspaceMode", Loc.T("workspace.mode_tip"));
        mode.Flyout = ModeMenu();
        var model = Picker(Ui.Row(5, modelProvider, modelSlash, modelName), "WorkspaceModel", Loc.T("workspace.model_tip"));
        model.Flyout = ModelPicker();
        var effort = Picker(effortLabel, "WorkspaceEffort", Loc.T("workspace.effort_tip"));
        effort.Flyout = EffortMenu();
        var send = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 13 },
            Width = 30,
            Height = 30,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(send, "WorkspaceSend");
        AutomationProperties.SetName(send, Loc.T("workspace.composer_send"));
        ToolTipService.SetToolTip(send, Loc.T("workspace.composer_send"));
        send.Click += (_, _) => SendOrStop();
        sendButton = send;
        // Preview, or the box (which takes line breaks) would eat Enter first. Only the Stop button stops a turn.
        composer.PreviewKeyDown += ComposerKey;

        var tools = new Grid { ColumnSpacing = 2 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) tools.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        FrameworkElement[] items = [attach, mode, model, effort, new Border(), ExtensionsButton(), send];
        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetColumn(items[i], i);
            tools.Children.Add(items[i]);
        }

        var box = new Border
        {
            Child = new StackPanel { Spacing = 4, Children = { composer, tools } },
            Padding = new Thickness(12, 8, 10, 8),
            CornerRadius = new CornerRadius(12),
            Background = Theme.Brush("Bg"),
            BorderBrush = Theme.Brush("Line"),
            BorderThickness = new Thickness(1),
        };

        var project = Picker(Ui.Row(8, new FontIcon { Glyph = "", FontSize = 13, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center }, projectLabel), "WorkspaceProject", Loc.T("workspace.project_tip"));
        project.Flyout = ProjectPicker();
        branchRow = Ui.Row(6, new FontIcon { Glyph = "", FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center }, branchLabel, branchDot);
        branchRow.Margin = new Thickness(8, 0, 0, 0);
        branchRow.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(branchRow, Loc.T("workspace.branch_tip"));
        AutomationProperties.SetAutomationId(branchLabel, "WorkspaceBranch");
        var place = new Grid { ColumnSpacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) place.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var extra = ExtraFoldersButton();
        Grid.SetColumn(extra, 1);
        Grid.SetColumn(branchRow, 2);
        Grid.SetColumn(pathLabel, 3);
        pathLabel.Margin = new Thickness(12, 0, 8, 0);
        place.Children.Add(project);
        place.Children.Add(extra);
        place.Children.Add(branchRow);
        place.Children.Add(pathLabel);

        var holder = new Grid { Padding = new Thickness(16, 8, 16, 12), MaxWidth = 900 };
        holder.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        holder.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        holder.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(box, 1);
        Grid.SetRow(place, 2);
        holder.Children.Add(queueBox);
        holder.Children.Add(box);
        holder.Children.Add(place);
        PaintComposer();
        if (lookups is not null)
            lookups.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                PaintComposer();
                FillModels();
            });
        return holder;
    }

    /// <summary>Puts the remembered choices and the folder on the composer's buttons.</summary>
    private void PaintComposer()
    {
        // With a session open the buttons show (and change) that session's choices; otherwise the ones a new session starts with.
        var session = OpenSessionView;
        var mode = session?.Mode ?? layout.ChatMode;
        modeLabel.Text = ModeLabel(mode);
        effortLabel.Text = EffortLabel(session?.Effort ?? layout.ChatEffort);
        var modelRef = session?.Model ?? layout.ChatModel;
        var (provider, name) = ModelParts(modelRef);
        modelProvider.Text = provider;
        modelProvider.Visibility = modelSlash.Visibility = provider.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        modelName.Text = name;
        ToolTipService.SetToolTip(modelName, modelRef.Length > 0 ? modelRef : name);
        var folder = session?.Folder.Length > 0 ? session.Folder : root;
        pathLabel.Text = folder;
        ToolTipService.SetToolTip(pathLabel, folder);
        projectLabel.Text = FolderName(folder);
        PaintExtraFolders();
        _ = ShowBranch();
    }

    private static string FolderName(string path) => System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path;

    private static string ModeLabel(string id) => id switch
    {
        ChatModes.Plan => Loc.T("workspace.mode_plan"),
        ChatModes.Manual => Loc.T("workspace.mode_manual"),
        ChatModes.Auto => Loc.T("workspace.mode_auto"),
        ChatModes.Bypass => Loc.T("workspace.mode_bypass"),
        _ => Loc.T("workspace.mode_build"),
    };

    private static string EffortLabel(string id) => id switch
    {
        ChatEfforts.None => Loc.T("workspace.effort_none"),
        ChatEfforts.Minimal => Loc.T("workspace.effort_minimal"),
        ChatEfforts.Low => Loc.T("workspace.effort_low"),
        ChatEfforts.Medium => Loc.T("workspace.effort_medium"),
        ChatEfforts.High => Loc.T("workspace.effort_high"),
        ChatEfforts.XHigh => Loc.T("workspace.effort_xhigh"),
        ChatEfforts.Max => Loc.T("workspace.effort_max"),
        "" => Loc.T("workspace.effort_default"),
        // An unknown level (not one ChatEfforts offers): shown as it is, not as the default.
        _ => id,
    };

    /// <summary>"provider" and "model" of a ref; no choice yet shows the default model's name alone.
    /// A preset name (no slash) shows as "preset → model", like the web picker's trigger.</summary>
    private (string Provider, string Name) ModelParts(string modelRef)
    {
        if (modelRef.Length == 0) return ("", Loc.T("workspace.model_default"));
        var provider = Mimi.Core.Desktop.ModelPicker.Provider(modelRef);
        if (provider.Length > 0) return (provider, modelRef[(provider.Length + 1)..]);
        var preset = lookups?.PickerPresets().FirstOrDefault(entry => string.Equals(entry.Name, modelRef, StringComparison.OrdinalIgnoreCase));
        return ("", preset is not null ? $"{preset.Name} → {ModelLabel(preset.Model)}" : modelRef);
    }

    private string ModelLabel(string modelRef)
    {
        var models = lookups?.PickerModels() ?? [];
        var model = models.FirstOrDefault(entry => string.Equals(entry.Ref, modelRef, StringComparison.OrdinalIgnoreCase));
        if (model is not null) return model.Label;
        var provider = Mimi.Core.Desktop.ModelPicker.Provider(modelRef);
        return provider.Length > 0 ? modelRef[(provider.Length + 1)..] : modelRef;
    }

    private static FontIcon Tick(bool on) => new() { Glyph = on ? "" : "", FontSize = 12 };

    private MenuFlyout ModeMenu()
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Top };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var id in ChatModes.All)
            {
                var item = new MenuFlyoutItem { Text = ModeLabel(id), Foreground = Theme.Brush("Ink"), Icon = Tick(id == (OpenSessionView?.Mode ?? layout.ChatMode)) };
                AutomationProperties.SetAutomationId(item, $"WorkspaceMode-{id}");
                item.Click += (_, _) => _ = ChooseMode(id);
                menu.Items.Add(item);
            }
        };
        return menu;
    }

    private async Task ChooseMode(string id)
    {
        var open = OpenSessionView;
        // Bypass skips every question: never by one stray click.
        if (id == ChatModes.Bypass && (open?.Mode ?? layout.ChatMode) != ChatModes.Bypass)
        {
            var ask = new ContentDialog
            {
                FlowDirection = LayoutDirection.Flow,
                XamlRoot = Content.XamlRoot,
                RequestedTheme = Theme.Element,
                Title = Loc.T("workspace.bypass_title"),
                Content = Loc.T("workspace.bypass_text"),
                PrimaryButtonText = Loc.T("workspace.bypass_confirm"),
                CloseButtonText = Loc.T("common.cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
        }
        if (open is not null)
        {
            // The session changes at once; its row and this button follow what the core sends back.
            board?.SetMode(open.Id, id, confirm: id == ChatModes.Bypass);
            return;
        }
        layout.ChatMode = id;
        save();
        PaintComposer();
    }

    private MenuFlyout EffortMenu()
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)), Placement = FlyoutPlacementMode.Top };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            // A model the catalog says has no reasoning mode takes no effort: only "default" stays on offer. Unknown = all on offer.
            var noEffort = lookups?.Reasoning(OpenSessionView?.Model ?? layout.ChatModel) == false;
            foreach (var id in ChatEfforts.All)
            {
                var item = new MenuFlyoutItem { Text = EffortLabel(id), Foreground = Theme.Brush("Ink"), Icon = Tick(id == (OpenSessionView?.Effort ?? layout.ChatEffort)), IsEnabled = !noEffort || id.Length == 0 };
                if (noEffort && id.Length > 0) ToolTipService.SetToolTip(item, Loc.T("workspace.effort_unsupported"));
                AutomationProperties.SetAutomationId(item, $"WorkspaceEffort-{(id.Length > 0 ? id : "default")}");
                item.Click += (_, _) =>
                {
                    if (OpenSessionView is { } open)
                    {
                        board?.SetEffort(open.Id, id);
                        return;
                    }
                    layout.ChatEffort = id;
                    save();
                    PaintComposer();
                };
                menu.Items.Add(item);
            }
        };
        return menu;
    }

    /// <summary>A search box over a scrolling list, in a popup: what the model and project pickers are made of.</summary>
    private Flyout SearchFlyout(TextBox search, StackPanel list, string placeholder, double width, Action fill)
    {
        search.PlaceholderText = placeholder;
        search.FontSize = 13;
        search.BorderThickness = new Thickness(0);
        search.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        search.Foreground = Theme.Brush("Ink");
        search.TextChanged += (_, _) => fill();
        var head = new Border { Child = search, Padding = new Thickness(6, 2, 6, 2), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var scroll = new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6) };
        var flyout = new Flyout
        {
            Content = new StackPanel { Width = width, Children = { head, scroll } },
            Placement = FlyoutPlacementMode.Top,
            FlyoutPresenterStyle = FlatPopup(),
        };
        flyout.Opening += (_, _) =>
        {
            search.Text = "";
            fill();
        };
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        return flyout;
    }

    /// <summary>The popup style of the composer's pickers: the window's theme, no inner padding (the lists pad themselves).</summary>
    private static Style FlatPopup()
    {
        var style = PopupStyle(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        return style;
    }

    /// <summary>One row of a picker list: a tick column, then the bold name and a fainter second part.</summary>
    private static Button Row(string id, bool current, string name, string? detail, Action pick)
    {
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis } } };
        if (!string.IsNullOrEmpty(detail)) text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = Theme.Brush("Faint"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tick = new FontIcon { Glyph = current ? "" : "", FontSize = 12, Foreground = Theme.Brush("Ink") };
        Grid.SetColumn(text, 1);
        grid.Children.Add(tick);
        grid.Children.Add(text);
        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 7, 8, 7),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, detail is { Length: > 0 } ? $"{name} {detail}" : name);
        button.Click += (_, _) => pick();
        return button;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 11.5, Foreground = Theme.Brush("Faint"), Margin = new Thickness(8, 10, 8, 4) };

    // ---------- the model ----------

    private Flyout ModelPicker()
    {
        modelFlyout = SearchFlyout(modelSearch, modelList, Loc.T("workspace.model_search"), 640, FillModels);
        // The default presenter caps a flyout near 456px, too narrow for the picker's columns.
        var wide = FlatPopup();
        wide.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 700));
        modelFlyout.FlyoutPresenterStyle = wide;
        return modelFlyout;
    }

    /// <summary>A brand tile: the baked white glyph PNG on the brand colour (OpenCode Go keeps its
    /// colours on white), or the label's first letter when no logo file ships.</summary>
    internal static FrameworkElement BrandTile(string logoFile, string label, double tile, double glyph)
    {
        var raw = logoFile == "opencode-go";
        var hex = raw ? "" : Mimi.Core.Hub.ProviderLogos.BrandColor(logoFile);
        var brush = hex.Length == 7 && byte.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
            && byte.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
            && byte.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)
            ? new SolidColorBrush(Microsoft.UI.Colors.White) { Color = Windows.UI.Color.FromArgb(255, r, g, b) }
            : raw ? new SolidColorBrush(Microsoft.UI.Colors.White) : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x44, 0x44, 0x44));
        var border = new Border { Width = tile, Height = tile, CornerRadius = new CornerRadius(6), Background = brush, BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        var file = logoFile.Length > 0 ? Path.Combine(AppContext.BaseDirectory, "Assets", "Providers", "Brand", logoFile + ".png") : "";
        if (file.Length > 0 && File.Exists(file))
        {
            var (shiftX, shiftY) = Mimi.Core.Hub.ProviderLogos.OpticalShift(logoFile);
            var image = new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 64, UriSource = new Uri(file) },
                Width = glyph, Height = glyph, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            if (shiftX != 0 || shiftY != 0) image.RenderTransform = new TranslateTransform { X = shiftX * glyph, Y = shiftY * glyph };
            border.Child = image;
        }
        else
        {
            border.Child = new TextBlock
            {
                Text = label.Length > 0 ? label[..1].ToUpperInvariant() : "?",
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                FontSize = tile * 0.45, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        }
        ToolTipService.SetToolTip(border, label);
        return border;
    }

    private static string PriceText(PickerModel model)
    {
        if (model.CostInput is not { } input) return Loc.T("workspace.model_price_unknown");
        var output = model.CostOutput is { } o ? FormattableString.Invariant($"${o:0.00}") : "—";
        return FormattableString.Invariant($"${input:0.00} · {output}/1M");
    }

    private void FillModels()
    {
        modelList.Children.Clear();
        var models = lookups?.PickerModels() ?? [];
        if (models.Count == 0)
        {
            // Before the settings view lands the plain list reads better than an empty tree.
            var known = lookups?.Get("models-only") ?? [];
            if (known.Count == 0)
            {
                modelList.Children.Add(Ui.Hint(Loc.T("workspace.model_none"), "Faint"));
                return;
            }
            models = known.Select(entry => new PickerModel(entry.Value, entry.Label, Mimi.Core.Desktop.ModelPicker.Provider(entry.Value), Mimi.Core.Desktop.ModelPicker.Provider(entry.Value), "—", null, null, null, null)).ToList();
        }
        var presets = lookups?.PickerPresets() ?? [];
        var current = OpenSessionView?.Model ?? layout.ChatModel;
        var groups = Mimi.Core.Desktop.ModelPicker.GroupsDetailed(models, modelSearch.Text, layout.FavoriteModels, presets, layout.RecentModels,
            collapsedModelProviders.ToList(),
            Loc.T("workspace.model_favorites"), Loc.T("workspace.model_presets"), Loc.T("workspace.model_recent"));
        if (groups.Count == 0)
        {
            // A search that matches nothing is not "no models": say which happened.
            var empty = modelSearch.Text.Trim().Length > 0 ? Loc.T("workspace.model_search_none") : Loc.T("workspace.model_none");
            modelList.Children.Add(Ui.Hint(empty, "Faint"));
            return;
        }
        foreach (var group in groups)
        {
            if (group.Kind == "provider")
            {
                var head = ProviderHead(group);
                modelList.Children.Add(head);
                if (!group.Collapsed)
                    foreach (var model in group.Models) modelList.Children.Add(ModelRow(model, showProvider: false, current));
                continue;
            }
            var heading = Heading(group.Heading);
            modelList.Children.Add(heading);
            foreach (var model in group.Models) modelList.Children.Add(ModelRow(model, showProvider: true, current));
            foreach (var preset in group.Presets) modelList.Children.Add(PresetRow(preset, models));
        }
    }

    private FrameworkElement ProviderHead(ModelPickerGroup group)
    {
        var logo = Mimi.Core.Hub.ProviderLogos.ProviderLogo(group.ProviderId);
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(BrandTile(logo, group.Heading, 26, 11.3));
        text.Children.Add(new TextBlock { Text = group.Heading, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center });
        var count = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        count.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        count.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var total = group.TotalCount > 0 ? group.TotalCount : group.Models.Count;
        var label = new TextBlock { Text = $"{Loc.T("workspace.model_count", ("count", total.ToString(System.Globalization.CultureInfo.InvariantCulture)))} {(group.Collapsed ? "▸" : "▾")}", FontSize = 11.5, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        count.Children.Add(label);
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(text);
        Grid.SetColumn(count, 1);
        grid.Children.Add(count);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceModelProvider-{group.ProviderId}");
        AutomationProperties.SetName(button, group.Heading);
        button.Click += (_, _) =>
        {
            if (collapsedModelProviders.Contains(group.ProviderId)) collapsedModelProviders.Remove(group.ProviderId);
            else collapsedModelProviders.Add(group.ProviderId);
            FillModels();
        };
        return button;
    }

    private FrameworkElement ModelRow(PickerModel model, bool showProvider, string current)
    {
        var content = ModelRowContent(model, showProvider, current);
        if (showProvider) return content;
        // Indented under its provider heading, with the tree guide line the mockup draws.
        content.Margin = new Thickness(24, 0, 0, 0);
        var host = new Grid();
        var guide = new Border { Width = 1, Background = Theme.Brush("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0) };
        host.Children.Add(guide);
        host.Children.Add(content);
        return host;
    }

    private FrameworkElement ModelRowContent(PickerModel model, bool showProvider, string current)
    {
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 6, 8, 6) };
        // 0 = Auto: the effort column sizes to its (possibly Thai) text instead of clipping it at a fixed 84px.
        double[] widths = showProvider ? [22, 1, 84, 56, 120, 22, 0] : [22, 1, 56, 120, 22, 0];
        for (var i = 0; i < widths.Length; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : widths[i] == 0 ? GridLength.Auto : new GridLength(widths[i]) });
        var col = 0;
        var logo = Mimi.Core.Hub.ProviderLogos.FamilyForModel(model.Ref);
        var tile = BrandTile(logo, model.Label, 22, 9.5);
        Grid.SetColumn(tile, col++);
        grid.Children.Add(tile);
        var name = new TextBlock { Text = model.Label, FontSize = 12.5, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Theme.Brush("Ink"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(name, model.Ref);
        Grid.SetColumn(name, col++);
        grid.Children.Add(name);
        if (showProvider)
        {
            var provider = new TextBlock { Text = model.ProviderLabel, FontSize = 12, Foreground = Theme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(provider, col++);
            grid.Children.Add(provider);
        }
        var type = new TextBlock { Text = model.Type.Length > 0 ? model.Type : "—", FontSize = 11, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(type, col++);
        grid.Children.Add(type);
        var priceKnown = model.CostInput is not null;
        var price = new TextBlock { Text = PriceText(model), FontSize = 11.5, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = priceKnown ? Theme.Brush("Ink2") : Theme.Brush("Warn"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (priceKnown && model.CostCacheRead is { } cache) ToolTipService.SetToolTip(price, Loc.T("workspace.cache_read_price", ("price", FormattableString.Invariant($"{cache:0.00}"))));
        Grid.SetColumn(price, col++);
        grid.Children.Add(price);
        var isFav = layout.FavoriteModels.Contains(model.Ref, StringComparer.OrdinalIgnoreCase);
        var star = new Button { Content = isFav ? "★" : "☆", FontSize = 14, Foreground = isFav ? Theme.Brush("Warn") : Theme.Brush("Faint"), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(star, $"WorkspaceModelFav-{model.Ref}");
        star.Click += (_, _) =>
        {
            if (isFav) layout.FavoriteModels.RemoveAll(existing => string.Equals(existing, model.Ref, StringComparison.OrdinalIgnoreCase));
            else layout.FavoriteModels.Add(model.Ref);
            save();
            FillModels();
        };
        Grid.SetColumn(star, col++);
        grid.Children.Add(star);
        var effortElement = EffortCell(model);
        Grid.SetColumn(effortElement, col);
        grid.Children.Add(effortElement);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = model.Ref == current ? Theme.Brush("AccentSoft") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceModel-{model.Ref}");
        AutomationProperties.SetName(button, model.Ref);
        button.Click += (_, _) => ChooseModel(model.Ref);
        return button;
    }

    private void ChooseModel(string modelRef)
    {
        RecentList.Touch(layout.RecentModels, modelRef, RecentList.MaxModels);
        var storedEffort = layout.ModelEfforts.TryGetValue(modelRef, out var effort) ? effort : null;
        if (OpenSessionView is { } open)
        {
            board?.SetModel(open.Id, modelRef);
            if (storedEffort is not null) board?.SetEffort(open.Id, storedEffort);
        }
        else
        {
            layout.ChatModel = modelRef;
            if (storedEffort is not null) layout.ChatEffort = storedEffort;
        }
        save();
        PaintComposer();
        modelFlyout?.Hide();
    }

    private FrameworkElement EffortCell(PickerModel model)
    {
        if (model.Reasoning == false)
            return new TextBlock { Text = "—", FontSize = 12, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var current = layout.ModelEfforts.TryGetValue(model.Ref, out var stored) ? stored : "";
        var button = new Button
        {
            Content = Loc.T("workspace.effort_of", ("value", EffortLabel(current))), FontSize = 11.5,
            Foreground = Theme.Brush("Ink2"), Padding = new Thickness(4, 2, 4, 2), CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(button, $"WorkspaceModelEffort-{model.Ref}");
        button.Click += (_, _) =>
        {
            var menu = new MenuFlyout { MenuFlyoutPresenterStyle = PopupStyle(typeof(MenuFlyoutPresenter)) };
            foreach (var id in ChatEfforts.All)
            {
                var item = new MenuFlyoutItem
                {
                    Text = id.Length == 0 ? Loc.T("workspace.effort_default_model") : EffortLabel(id),
                    Foreground = Theme.Brush("Ink"),
                    Icon = Tick(id == current),
                };
                AutomationProperties.SetAutomationId(item, $"WorkspaceModelEffort-{model.Ref}-{(id.Length > 0 ? id : "default")}");
                item.Click += (_, _) =>
                {
                    if (id.Length == 0) layout.ModelEfforts.Remove(model.Ref);
                    else layout.ModelEfforts[model.Ref] = id;
                    // Choosing an effort never picks the row's model — unless it already is the current one.
                    if (model.Ref == (OpenSessionView?.Model ?? layout.ChatModel))
                    {
                        if (OpenSessionView is { } open) board?.SetEffort(open.Id, id);
                        else layout.ChatEffort = id;
                    }
                    save();
                    PaintComposer();
                    FillModels();
                };
                menu.Items.Add(item);
            }
            menu.ShowAt(button);
        };
        return button;
    }

    private FrameworkElement PresetRow(PickerPreset preset, IReadOnlyList<PickerModel> models)
    {
        var model = models.FirstOrDefault(entry => string.Equals(entry.Ref, preset.Model, StringComparison.OrdinalIgnoreCase));
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 6, 8, 6) };
        double[] widths = [22, 1, 84, 56, 120, 22, 0];
        for (var i = 0; i < widths.Length; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : widths[i] == 0 ? GridLength.Auto : new GridLength(widths[i]) });
        var logo = Mimi.Core.Hub.ProviderLogos.FamilyForModel(preset.Model);
        var tile = BrandTile(logo, model?.Label ?? preset.Model, 22, 9.5);
        grid.Children.Add(tile);
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = preset.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("Ink"), VerticalAlignment = VerticalAlignment.Center });
        name.Children.Add(new TextBlock { Text = $"→ {model?.Label ?? preset.Model}", FontSize = 12.5, Foreground = Theme.Brush("Faint"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        var provider = new TextBlock { Text = model?.ProviderLabel ?? Mimi.Core.Desktop.ModelPicker.Provider(preset.Model), FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(provider, 2);
        grid.Children.Add(provider);
        var type = new TextBlock { Text = model?.Type ?? "—", FontSize = 11, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(type, 3);
        grid.Children.Add(type);
        var price = new TextBlock
        {
            Text = model is null ? Loc.T("workspace.model_price_unknown") : PriceText(model), FontSize = 11.5,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = model?.CostInput is null ? Theme.Brush("Warn") : Theme.Brush("Ink2"),
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(price, 4);
        grid.Children.Add(price);
        var chip = new Border
        {
            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), BorderBrush = Theme.Brush("Accent"),
            Background = Theme.Brush("AccentSoft"), Padding = new Thickness(7, 2, 7, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        chip.Child = new TextBlock { Text = Loc.T("workspace.effort_chip", ("value", preset.Reasoning is { Length: > 0 } reasoning ? EffortLabel(reasoning) : Loc.T("workspace.effort_preset"))), FontSize = 11.5, Foreground = Theme.Brush("Accent") };
        Grid.SetColumn(chip, 6);
        grid.Children.Add(chip);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"WorkspacePreset-{preset.Name}");
        AutomationProperties.SetName(button, preset.Name);
        button.Click += (_, _) =>
        {
            // Send the preset's name, not its model: the core resolves the whole preset
            // (temperature/topP/topK/maxOutputTokens/minTokens/penalties, not just effort),
            // exactly like the web picker. Setting effort separately would drop the rest.
            if (OpenSessionView is { } open)
            {
                board?.SetModel(open.Id, preset.Name);
            }
            else
            {
                layout.ChatModel = preset.Name;
            }
            save();
            PaintComposer();
            modelFlyout?.Hide();
        };
        return button;
    }

    // ---------- the project ----------

    private Flyout ProjectPicker()
    {
        projectFlyout = SearchFlyout(projectSearch, projectList, Loc.T("workspace.project_search"), 440, FillProjects);
        return projectFlyout;
    }

    private void FillProjects()
    {
        projectList.Children.Clear();
        var folders = new List<string> { root };
        foreach (var folder in layout.RecentFolders.Concat(config.PcAgent.Folders))
            if (Directory.Exists(folder) && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
        var words = projectSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shown = folders.Where(folder => words.All(word => folder.Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        if (shown.Count == 0) projectList.Children.Add(Ui.Hint(Loc.T("workspace.project_none"), "Faint"));
        foreach (var folder in shown)
            projectList.Children.Add(Row($"WorkspaceProject-{FolderName(folder)}", string.Equals(folder, root, StringComparison.OrdinalIgnoreCase), FolderName(folder), folder, () =>
            {
                projectFlyout?.Hide();
                SwitchRoot(folder);
            }));
        var add = Row("WorkspaceProjectAdd", false, Loc.T("workspace.project_add"), "Ctrl+O", () =>
        {
            projectFlyout?.Hide();
            _ = ChooseRoot();
        });
        add.Margin = new Thickness(0, 6, 0, 0);
        projectList.Children.Add(add);
    }

    // ---------- the git branch ----------

    /// <summary>The branch of the folder and whether it has uncommitted changes; hidden when the folder is not a git checkout.</summary>
    private async Task ShowBranch()
    {
        var folder = root;
        var (branch, dirty) = await Task.Run(() =>
        {
            try
            {
                if (Programs.Resolve("git") is null || !Directory.Exists(folder)) return ("", false);
                var name = GitOutput("rev-parse", "--abbrev-ref", "HEAD").Trim();
                return string.IsNullOrEmpty(name) ? ("", false) : (name, GitOutput("status", "--porcelain").Length > 0);
            }
            catch (Exception)
            {
                return ("", false);
            }
        });
        if (folder != root || branchRow is null) return;
        branchLabel.Text = branch;
        branchDot.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        branchRow.Visibility = branch.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly TextBlock usageText = new() { FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The header's counter: the tokens the open session's model calls used and what they cost (zero until it runs).</summary>
    private FrameworkElement UsageChip()
    {
        PaintUsage();
        var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Children = { usageText } };
        AutomationProperties.SetAutomationId(chip, "WorkspaceUsage");
        AutomationProperties.SetName(chip, Loc.T("workspace.usage_tip"));
        ToolTipService.SetToolTip(chip, Loc.T("workspace.usage_tip"));
        return chip;
    }

    private void PaintUsage()
    {
        var usage = code?.Timeline is null ? new CodeUsageView() : code.Usage;
        var tokens = usage.Tokens >= 1_000_000 ? $"{usage.Tokens / 1_000_000.0:0.#}M" : usage.Tokens >= 1000 ? $"{usage.Tokens / 1000}k" : usage.Tokens.ToString();
        usageText.Text = Loc.T("workspace.usage_text", ("tokens", tokens), ("cost", usage.CostUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>What a choice that acts on a session says while there is none.</summary>
    private async Task NeedsSession(string what)
    {
        await new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Element,
            Title = what,
            Content = Loc.T("workspace.menu_needs_session"),
            CloseButtonText = Loc.T("common.close"),
        }.ShowAsync();
    }
}
