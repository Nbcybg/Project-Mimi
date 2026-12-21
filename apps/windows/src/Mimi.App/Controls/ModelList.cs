using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.App.Views;
using Mimi.Core;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;

namespace Mimi.App.Controls;

/// <summary>What one model list is for. Everything else about it is the same everywhere.</summary>
internal sealed class ModelListOptions
{
    public required Func<Lookups?> Lookups { get; init; }
    /// <summary>The ref (or preset name) in use now.</summary>
    public required Func<string> Current { get; init; }
    public required Action<string> Pick { get; init; }
    /// <summary>The automation ids start with this: {Prefix}Model-{ref}, {Prefix}ModelFav-{ref}, …</summary>
    public string Prefix { get; init; } = "Form";
    /// <summary>The words of the first row, which picks nothing (""); null = no such row.</summary>
    public string? Empty { get; init; }
    /// <summary>Whether a preset can be chosen here (not where only a real model will do).</summary>
    public bool Presets { get; init; } = true;
    /// <summary>Only models that fit this capability (a ModelKey: vision_model, image_model…) are
    /// offered — the core refuses the rest at save time, so the list must not offer them either.
    /// The choice already in use stays listed even when it no longer fits.</summary>
    public string? Capability { get; init; }
    /// <summary>The effort cell of a row (the Workspace's); null = no such column.</summary>
    public Func<PickerModel, FrameworkElement>? Effort { get; init; }
    /// <summary>The effort a preset locks, as words (beside the effort column).</summary>
    public Func<PickerPreset, string>? PresetEffort { get; init; }
}

/// <summary>
/// The one list of models (the Workspace picker): a search head, Favorites and Recent, the presets, then
/// each provider with its models indented under it. Every column past the name has a fixed width, so the
/// provider, type, price, star and effort of all rows line up whatever their words are. In a narrow
/// window the list is as wide as the window allows and drops columns instead of losing them off the side.
/// </summary>
internal sealed class ModelList
{
    private const double ProviderWidth = 88, TypeWidth = 40, PriceWidth = 118, StarWidth = 26, EffortWidth = 140;

    private readonly ModelListOptions options;
    private readonly TextBox search = new() { FontSize = 13, BorderThickness = new Thickness(0) };
    // Only the rows on screen are made (an ItemsRepeater, like the tools card): a StackPanel of
    // every model built hundreds of rows — each with a logo tile — and opening the list (or each
    // search keystroke) took seconds when many providers are connected.
    private readonly ItemsRepeater list = new() { Layout = new StackLayout { Spacing = 0 } };
    private readonly StackPanel content;
    private readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    private double width;
    private string fillCurrent = "";
    private IReadOnlyList<PickerModel> fillModels = [];
    /// <summary>A pop-up opening is queued (or playing): a newer open or a close cancels it.</summary>
    private int popupGeneration;
    /// <summary>The panel is fading away: the next hide really closes it.</summary>
    private bool popupClosing;

    private sealed record EmptyItem(string Words);
    private sealed record HintItem(string Text);
    private sealed record HeadingItem(string Text);
    private sealed record ProviderItem(ModelPickerGroup Group);
    private sealed record ModelItem(PickerModel Model, bool ShowProvider);
    private sealed record PresetItem(PickerPreset Preset);

    /// <summary>No room for the provider and type columns; the name's tooltip says them instead.</summary>
    private bool Narrow => width < 620;

    /// <summary>With an effort column, the narrowest windows have no room for the price either.</summary>
    private bool ShowPrice => options.Effort is null || width >= 520;

    public ModelList(ModelListOptions options, double width = 690)
    {
        this.options = options;
        this.width = width;
        search.PlaceholderText = Loc.T("workspace.model_search");
        AutomationProperties.SetAutomationId(search, $"{options.Prefix}ModelSearch");
        AutomationProperties.SetName(search, search.PlaceholderText);
        search.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        search.TextChanged += (_, _) => Fill();
        list.ItemTemplate = new RowFactory(item => item switch
        {
            EmptyItem empty => EmptyRow(empty.Words, fillCurrent.Length == 0),
            HintItem hint => Ui.Hint(hint.Text, "Faint"),
            HeadingItem heading => new TextBlock { Text = heading.Text, FontSize = 12, Foreground = Theme.Brush("Faint"), Margin = new Thickness(8, 10, 8, 4) },
            ProviderItem provider => ProviderHead(provider.Group),
            ModelItem model when model.ShowProvider => ModelRow(model.Model, true, fillCurrent),
            ModelItem model => Indented(ModelRow(model.Model, false, fillCurrent)),
            PresetItem preset => PresetRow(preset.Preset, fillModels, fillCurrent),
            _ => new TextBlock(),
        });
        var head = new Border { Child = search, Padding = new Thickness(6, 2, 6, 2), BorderThickness = new Thickness(0, 0, 0, 1) };
        var scroll = new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 6, 10, 6) };
        content = new StackPanel { Width = width, Children = { head, scroll } };
        Flyout = new Flyout { Content = content };
        Flyout.Opening += (_, _) =>
        {
            // The theme may have changed since this list was built.
            search.Foreground = Theme.Brush("Ink");
            head.BorderBrush = Theme.Brush("Line");
            Flyout.FlyoutPresenterStyle = Presenter();
            // A flyout cannot leave its window: draw the list to fit the one it opens in.
            var room = (Flyout.Target?.XamlRoot ?? Flyout.XamlRoot)?.Size.Width ?? width + 20;
            this.width = content.Width = Math.Clamp(room - 20, 280, width);
            search.Text = "";
            Fill();
        };
        Flyout.Opened += (_, _) =>
        {
            search.Focus(FocusState.Programmatic);
            popupClosing = false;
            if (!Motion.Micro) return;
            var token = ++popupGeneration;
            // After layout: the panel has its size and the repeater has made the rows on screen.
            content.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (token != popupGeneration || !Motion.Micro) return;
                var side = SideOf(Flyout.Placement);
                Motion.PopupIn(PopupPanel(), side);
                var rows = new List<FrameworkElement>();
                for (var i = 0; i < MotionTokens.PopupRows; i++)
                    if (list.TryGetElement(i) is FrameworkElement row) rows.Add(row);
                Motion.PopupRows(rows, side);
            });
        };
        Flyout.Closing += (_, args) =>
        {
            popupGeneration++;
            if (popupClosing || !Motion.Micro) return;
            args.Cancel = true;
            popupClosing = true;
            Motion.PopupOut(PopupPanel(), () => Flyout.Hide());
        };
    }

    public Flyout Flyout { get; }

    /// <summary>The panel a pop-up animation moves: the flyout's own frame when it can be found, else the content.</summary>
    private FrameworkElement PopupPanel()
    {
        for (DependencyObject? node = content; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is FlyoutPresenter presenter) return presenter;
        return content;
    }

    /// <summary>Which side of the list faces the box it opens from, from where the flyout is placed.</summary>
    private static Motion.PopupSide SideOf(FlyoutPlacementMode placement)
    {
        // By the first word of the placement only: the edge-aligned forms open from the same side.
        var name = placement.ToString();
        return name.StartsWith("Top", StringComparison.Ordinal) ? Motion.PopupSide.Bottom
            : name.StartsWith("Bottom", StringComparison.Ordinal) ? Motion.PopupSide.Top
            : name.StartsWith("Left", StringComparison.Ordinal) ? Motion.PopupSide.Right
            : name.StartsWith("Right", StringComparison.Ordinal) ? Motion.PopupSide.Left
            : Motion.PopupSide.Bottom;
    }

    private static Style Presenter()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Theme.Brush("Panel")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.Brush("Line")));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        // The default presenter caps a flyout near 456px, too narrow for the columns.
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 720.0));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, Theme.Element));
        return style;
    }

    private static WorkspaceLayoutState? Layout => (Application.Current as App)?.Config.WorkspaceLayout;

    private static void Save() => (Application.Current as App)?.SaveConfig(later: true);

    public static string Price(PickerModel model) =>
        model.CostInput is { } input
            ? FormattableString.Invariant($"${input:0.00} · {(model.CostOutput is { } output ? $"${output:0.00}" : "—")}/1M")
            : Loc.T("workspace.model_price_unknown");

    /// <summary>The connected models; the plain list stands in until the settings view lands.</summary>
    private static IReadOnlyList<PickerModel> Models(Lookups? lookups)
    {
        var models = lookups?.PickerModels() ?? [];
        if (models.Count > 0) return models;
        return (lookups?.Get("models-only") ?? [])
            .Select(entry => new PickerModel(entry.Value, entry.Label, ModelPicker.Provider(entry.Value), ModelPicker.Provider(entry.Value), "—", null, null, null, null))
            .ToList();
    }

    /// <summary>Draws the list again (also while it is closed: the next opening is instant).
    /// Only the row descriptors are built here; the repeater makes the elements on screen.</summary>
    public void Fill()
    {
        var lookups = options.Lookups();
        var all = Models(lookups);
        fillModels = all;
        var current = options.Current();
        fillCurrent = current;
        var items = new List<object>();
        if (options.Empty is { } empty) items.Add(new EmptyItem(empty));

        var models = all;
        if (options.Capability is { } capability)
        {
            var fit = all.Where(model => ModelPicker.FitsCapability(model, capability)).ToList();
            // The choice in use stays offered even when it no longer fits, so it can be seen and changed.
            foreach (var kept in all.Where(model => string.Equals(model.Ref, current, StringComparison.OrdinalIgnoreCase)
                && !fit.Any(entry => string.Equals(entry.Ref, model.Ref, StringComparison.OrdinalIgnoreCase))))
                fit.Insert(0, kept);
            models = fit;
        }
        if (models.Count == 0)
        {
            items.Add(new HintItem(Loc.T("workspace.model_none")));
            list.ItemsSource = items;
            return;
        }
        var layout = Layout;
        var presets = options.Presets ? lookups?.PickerPresets() ?? [] : [];
        if (options.Capability is { } cap)
        {
            // A preset is offered where its model fits (or its model is unknown / it is the choice in use).
            presets = presets.Where(preset => string.Equals(preset.Name, current, StringComparison.OrdinalIgnoreCase)
                || all.FirstOrDefault(model => string.Equals(model.Ref, preset.Model, StringComparison.OrdinalIgnoreCase)) is not { } underlying
                || ModelPicker.FitsCapability(underlying, cap)).ToList();
        }
        var groups = ModelPicker.GroupsDetailed(models, search.Text, layout?.FavoriteModels ?? [], presets, layout?.RecentModels ?? [],
            collapsed.ToList(), Loc.T("workspace.model_favorites"), Loc.T("workspace.model_presets"), Loc.T("workspace.model_recent"));
        if (groups.Count == 0)
        {
            // A search that matches nothing is not "no models": say which happened.
            items.Add(new HintItem(search.Text.Trim().Length > 0 ? Loc.T("workspace.model_search_none") : Loc.T("workspace.model_none")));
            list.ItemsSource = items;
            return;
        }
        foreach (var group in groups)
        {
            if (group.Kind == "provider")
            {
                items.Add(new ProviderItem(group));
                if (group.Collapsed) continue;
                foreach (var model in group.Models) items.Add(new ModelItem(model, false));
                continue;
            }
            items.Add(new HeadingItem(group.Heading));
            foreach (var model in group.Models) items.Add(new ModelItem(model, true));
            foreach (var preset in group.Presets) items.Add(new PresetItem(preset));
        }
        list.ItemsSource = items;
    }

    /// <summary>The columns every row shares: tile, name, [provider], type, price, star, [effort].</summary>
    private Grid Columns(bool showProvider)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 6, 8, 6), MinHeight = 36 };
        void Add(GridLength width) => grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Add(new GridLength(22));
        Add(new GridLength(1, GridUnitType.Star));
        if (showProvider && !Narrow) Add(new GridLength(ProviderWidth));
        if (!Narrow) Add(new GridLength(TypeWidth));
        if (ShowPrice) Add(new GridLength(PriceWidth));
        Add(new GridLength(StarWidth));
        if (options.Effort is not null) Add(new GridLength(Narrow ? 104 : EffortWidth));
        return grid;
    }

    private static void Put(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static TextBlock Cell(string text, double size, string brush) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Theme.Brush(brush),
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock PriceCell(PickerModel? model)
    {
        var known = model?.CostInput is not null;
        var price = Cell(model is null ? Loc.T("workspace.model_price_unknown") : Price(model), 12, known ? "Ink2" : "Warn");
        price.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        price.TextAlignment = TextAlignment.Right;
        if (known && model!.CostCacheRead is { } cache) ToolTipService.SetToolTip(price, Loc.T("workspace.cache_read_price", ("price", FormattableString.Invariant($"{cache:0.00}"))));
        return price;
    }

    private Button RowButton(Grid grid, bool current, string id, string name, Action pick)
    {
        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = current ? Theme.Brush("AccentSoft") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => pick();
        return button;
    }

    private void Choose(string reference, bool isModel)
    {
        if (isModel && Layout is { } layout)
        {
            RecentList.Touch(layout.RecentModels, reference, RecentList.MaxModels);
            Save();
        }
        options.Pick(reference);
        Flyout.Hide();
    }

    private FrameworkElement EmptyRow(string words, bool current)
    {
        var grid = Columns(showProvider: false);
        var text = Cell(words, 13, "Ink2");
        Grid.SetColumnSpan(text, grid.ColumnDefinitions.Count - 1);
        Put(grid, text, 1);
        return RowButton(grid, current, $"{options.Prefix}Model-default", words, () => Choose("", isModel: false));
    }

    private FrameworkElement ModelRow(PickerModel model, bool showProvider, string current)
    {
        var grid = Columns(showProvider);
        var column = 0;
        Put(grid, Workspace.BrandTile(ProviderLogos.FamilyForModel(model.Ref), model.Label, 22, 11), column++);
        var name = Cell(model.Label, 13, "Ink");
        name.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        ToolTipService.SetToolTip(name, Narrow ? $"{model.Ref}\n{model.ProviderLabel} · {Price(model)}" : model.Ref);
        Put(grid, name, column++);
        if (showProvider && !Narrow) Put(grid, Cell(model.ProviderLabel, 12, "Muted"), column++);
        if (!Narrow) Put(grid, Cell(model.Type.Length > 0 ? model.Type : "—", 11, "Muted"), column++);
        if (ShowPrice) Put(grid, PriceCell(model), column++);
        if (Layout is { } layout)
        {
            var favorite = layout.FavoriteModels.Contains(model.Ref, StringComparer.OrdinalIgnoreCase);
            var star = new Button
            {
                Content = favorite ? "★" : "☆", FontSize = 14, Foreground = Theme.Brush(favorite ? "Warn" : "Faint"),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, Width = StarWidth, Height = 24, VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(star, $"{options.Prefix}ModelFav-{model.Ref}");
            star.Click += (_, _) =>
            {
                if (favorite) layout.FavoriteModels.RemoveAll(existing => string.Equals(existing, model.Ref, StringComparison.OrdinalIgnoreCase));
                else layout.FavoriteModels.Add(model.Ref);
                Save();
                Fill();
            };
            Put(grid, star, column);
        }
        column++;
        if (options.Effort is { } effort) Put(grid, effort(model), column);
        return RowButton(grid, string.Equals(model.Ref, current, StringComparison.OrdinalIgnoreCase), $"{options.Prefix}Model-{model.Ref}", model.Ref, () => Choose(model.Ref, isModel: true));
    }

    private FrameworkElement PresetRow(PickerPreset preset, IReadOnlyList<PickerModel> models, string current)
    {
        var model = models.FirstOrDefault(entry => string.Equals(entry.Ref, preset.Model, StringComparison.OrdinalIgnoreCase));
        var grid = Columns(showProvider: true);
        Put(grid, Workspace.BrandTile(ProviderLogos.FamilyForModel(preset.Model), model?.Label ?? preset.Model, 22, 11), 0);
        // The name keeps its words; what it points at gives way.
        var name = new Grid { ColumnSpacing = 6 };
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = Cell(preset.Name, 13, "Ink");
        title.FontWeight = FontWeights.SemiBold;
        name.Children.Add(title);
        var target = Cell($"→ {model?.Label ?? preset.Model}", 13, "Faint");
        ToolTipService.SetToolTip(target, preset.Model);
        Put(name, target, 1);
        Put(grid, name, 1);
        var column = 2;
        if (!Narrow)
        {
            Put(grid, Cell(model?.ProviderLabel ?? ModelPicker.Provider(preset.Model), 12, "Muted"), column++);
            Put(grid, Cell(model?.Type ?? "—", 11, "Muted"), column++);
        }
        if (ShowPrice) Put(grid, PriceCell(model), column);
        if (options.Effort is not null && options.PresetEffort is { } words)
        {
            var label = Cell(words(preset), 12, "Accent");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var chip = new Border
            {
                Child = label, Height = 24, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
                BorderBrush = Theme.Brush("Accent"), Background = Theme.Brush("AccentSoft"), Padding = new Thickness(6, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            };
            Put(grid, chip, grid.ColumnDefinitions.Count - 1);
        }
        return RowButton(grid, string.Equals(preset.Name, current, StringComparison.OrdinalIgnoreCase), $"{options.Prefix}Preset-{preset.Name}", preset.Name, () => Choose(preset.Name, isModel: false));
    }

    private FrameworkElement ProviderHead(ModelPickerGroup group)
    {
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Workspace.BrandTile(ProviderLogos.ProviderLogo(group.ProviderId), group.Heading, 26, 11.3));
        var heading = Cell(group.Heading, 13, "Ink");
        heading.FontWeight = FontWeights.SemiBold;
        text.Children.Add(heading);
        var total = group.TotalCount > 0 ? group.TotalCount : group.Models.Count;
        var count = Cell($"{Loc.T("workspace.model_count", ("count", total.ToString(System.Globalization.CultureInfo.InvariantCulture)))} {(group.Collapsed ? "+" : "−")}", 12, "Faint");
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);
        Put(grid, count, 1);
        var button = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetAutomationId(button, $"{options.Prefix}ModelProvider-{group.ProviderId}");
        AutomationProperties.SetName(button, group.Heading);
        button.Click += (_, _) =>
        {
            if (!collapsed.Remove(group.ProviderId)) collapsed.Add(group.ProviderId);
            Fill();
        };
        return button;
    }

    /// <summary>Under its provider heading, with the tree guide line.</summary>
    private static FrameworkElement Indented(FrameworkElement row)
    {
        row.Margin = new Thickness(24, 0, 0, 0);
        var host = new Grid();
        host.Children.Add(new Border { Width = 1, Background = Theme.Brush("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0) });
        host.Children.Add(row);
        return host;
    }

    /// <summary>
    /// A form's model field: a button that shows the chosen model's tile, name and provider, and opens the
    /// list under it. <paramref name="options"/>.Pick stores the value; the face follows by itself.
    /// </summary>
    public static Button Field(ModelListOptions options, string name, string? id = null, string? placeholder = null)
    {
        var tile = new ContentControl { VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
        var label = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var provider = new TextBlock { FontSize = 12, Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        var face = new Grid { ColumnSpacing = 8, MinHeight = 24 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var chevron = new FontIcon { Glyph = "", FontSize = 11, Foreground = Theme.Brush("Muted") };
        Put(face, tile, 0);
        Put(face, label, 1);
        Put(face, provider, 2);
        Put(face, chevron, 3);
        var button = new Button
        {
            Content = face, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6, 12, 6),
            // A field, not a command: the corners of the text boxes beside it.
            CornerRadius = new CornerRadius(12),
        };
        AutomationProperties.SetName(button, name);
        if (id is not null) AutomationProperties.SetAutomationId(button, id);

        void Paint()
        {
            var current = options.Current();
            var lookups = options.Lookups();
            var chosen = Models(lookups).FirstOrDefault(model => string.Equals(model.Ref, current, StringComparison.OrdinalIgnoreCase));
            var preset = chosen is null && options.Presets ? lookups?.PickerPresets().FirstOrDefault(entry => string.Equals(entry.Name, current, StringComparison.OrdinalIgnoreCase)) : null;
            var reference = chosen?.Ref ?? preset?.Model;
            tile.Content = reference is null ? null : Workspace.BrandTile(ProviderLogos.FamilyForModel(reference), chosen?.Label ?? current, 22, 11);
            label.Text = chosen?.Label ?? (preset is not null ? $"{preset.Name} → {preset.Model}" : current.Length > 0 ? current : placeholder ?? options.Empty ?? Loc.T("form.empty"));
            label.Foreground = Theme.Brush(current.Length > 0 ? "Ink" : "Muted");
            provider.Text = chosen?.ProviderLabel ?? "";
        }

        var picker = new ModelList(new ModelListOptions
        {
            Lookups = options.Lookups,
            Current = options.Current,
            Pick = value =>
            {
                options.Pick(value);
                Paint();
            },
            Prefix = options.Prefix,
            Empty = options.Empty,
            Presets = options.Presets,
            Capability = options.Capability,
        });
        picker.Flyout.Placement = LayoutDirection.TrailingEdge;
        button.Flyout = picker.Flyout;
        Paint();
        return button;
    }
}
