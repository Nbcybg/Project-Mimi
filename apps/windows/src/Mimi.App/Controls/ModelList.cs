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
    private readonly StackPanel list = new();
    private readonly StackPanel content;
    private readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    private double width;

    /// <summary>No room for the provider and type columns; the name's tooltip says them instead.</summary>
    private bool Narrow => width < 620;

    /// <summary>With an effort column, the narrowest windows have no room for the price either.</summary>
    private bool ShowPrice => options.Effort is null || width >= 520;

    public ModelList(ModelListOptions options, double width = 690)
    {
        this.options = options;
        this.width = width;
        search.PlaceholderText = Loc.T("workspace.model_search");
        search.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        search.TextChanged += (_, _) => Fill();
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
        Flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
    }

    public Flyout Flyout { get; }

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

    /// <summary>Draws the list again (also while it is closed: the next opening is instant).</summary>
    public void Fill()
    {
        list.Children.Clear();
        var lookups = options.Lookups();
        var models = Models(lookups);
        var current = options.Current();
        if (options.Empty is { } empty) list.Children.Add(EmptyRow(empty, current.Length == 0));
        if (models.Count == 0)
        {
            list.Children.Add(Ui.Hint(Loc.T("workspace.model_none"), "Faint"));
            return;
        }
        var layout = Layout;
        var presets = options.Presets ? lookups?.PickerPresets() ?? [] : [];
        var groups = ModelPicker.GroupsDetailed(models, search.Text, layout?.FavoriteModels ?? [], presets, layout?.RecentModels ?? [],
            collapsed.ToList(), Loc.T("workspace.model_favorites"), Loc.T("workspace.model_presets"), Loc.T("workspace.model_recent"));
        if (groups.Count == 0)
        {
            // A search that matches nothing is not "no models": say which happened.
            list.Children.Add(Ui.Hint(search.Text.Trim().Length > 0 ? Loc.T("workspace.model_search_none") : Loc.T("workspace.model_none"), "Faint"));
            return;
        }
        foreach (var group in groups)
        {
            if (group.Kind == "provider")
            {
                list.Children.Add(ProviderHead(group));
                if (group.Collapsed) continue;
                foreach (var model in group.Models) list.Children.Add(Indented(ModelRow(model, showProvider: false, current)));
                continue;
            }
            list.Children.Add(new TextBlock { Text = group.Heading, FontSize = 11.5, Foreground = Theme.Brush("Faint"), Margin = new Thickness(8, 10, 8, 4) });
            foreach (var model in group.Models) list.Children.Add(ModelRow(model, showProvider: true, current));
            foreach (var preset in group.Presets) list.Children.Add(PresetRow(preset, models, current));
        }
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
        var price = Cell(model is null ? Loc.T("workspace.model_price_unknown") : Price(model), 11.5, known ? "Ink2" : "Warn");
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
        var text = Cell(words, 12.5, "Ink2");
        Grid.SetColumnSpan(text, grid.ColumnDefinitions.Count - 1);
        Put(grid, text, 1);
        return RowButton(grid, current, $"{options.Prefix}Model-default", words, () => Choose("", isModel: false));
    }

    private FrameworkElement ModelRow(PickerModel model, bool showProvider, string current)
    {
        var grid = Columns(showProvider);
        var column = 0;
        Put(grid, Workspace.BrandTile(ProviderLogos.FamilyForModel(model.Ref), model.Label, 22, 9.5), column++);
        var name = Cell(model.Label, 12.5, "Ink");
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
        Put(grid, Workspace.BrandTile(ProviderLogos.FamilyForModel(preset.Model), model?.Label ?? preset.Model, 22, 9.5), 0);
        // The name keeps its words; what it points at gives way.
        var name = new Grid { ColumnSpacing = 6 };
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = Cell(preset.Name, 12.5, "Ink");
        title.FontWeight = FontWeights.SemiBold;
        name.Children.Add(title);
        var target = Cell($"→ {model?.Label ?? preset.Model}", 12.5, "Faint");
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
            var label = Cell(words(preset), 11.5, "Accent");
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
        var count = Cell($"{Loc.T("workspace.model_count", ("count", total.ToString(System.Globalization.CultureInfo.InvariantCulture)))} {(group.Collapsed ? "▸" : "▾")}", 11.5, "Faint");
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
        var chevron = new FontIcon { Glyph = "", FontSize = 10, Foreground = Theme.Brush("Muted") };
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
            tile.Content = reference is null ? null : Workspace.BrandTile(ProviderLogos.FamilyForModel(reference), chosen?.Label ?? current, 22, 9.5);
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
        });
        picker.Flyout.Placement = LayoutDirection.TrailingEdge;
        button.Flyout = picker.Flyout;
        Paint();
        return button;
    }
}
