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
        var (provider, name) = ModelParts(session?.Model ?? layout.ChatModel);
        modelProvider.Text = provider;
        modelProvider.Visibility = modelSlash.Visibility = provider.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        modelName.Text = name;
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
        ChatEfforts.Low => Loc.T("workspace.effort_low"),
        ChatEfforts.High => Loc.T("workspace.effort_high"),
        ChatEfforts.Max => Loc.T("workspace.effort_max"),
        "" => Loc.T("workspace.effort_default"),
        // A level the menu does not offer (a favourite model's "medium"): shown as it is, not as the default.
        _ => id,
    };

    /// <summary>"provider" and "model" of a ref; no choice yet shows the default model's name alone.</summary>
    private (string Provider, string Name) ModelParts(string modelRef)
    {
        if (modelRef.Length == 0) return ("", Loc.T("workspace.model_default"));
        var provider = Mimi.Core.Desktop.ModelPicker.Provider(modelRef);
        return (provider, provider.Length > 0 ? modelRef[(provider.Length + 1)..] : modelRef);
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
        modelFlyout = SearchFlyout(modelSearch, modelList, Loc.T("workspace.model_search"), 420, FillModels);
        return modelFlyout;
    }

    private void FillModels()
    {
        modelList.Children.Clear();
        var known = lookups?.Get("models-only") ?? [];
        if (known.Count == 0)
        {
            modelList.Children.Add(Ui.Hint(Loc.T("workspace.model_none"), "Faint"));
            return;
        }
        // The list shows each model's name; the ref (provider/model) is what is kept.
        var models = known.Select(entry => (Ref: entry.Value, Label: entry.Label)).ToList();
        foreach (var group in Mimi.Core.Desktop.ModelPicker.Groups(models, modelSearch.Text, layout.RecentModels, Loc.T("workspace.model_recent")))
        {
            if (group.Heading.Length > 0) modelList.Children.Add(Heading(group.Heading));
            foreach (var (modelRef, label) in group.Models)
                modelList.Children.Add(Row($"WorkspaceModel-{modelRef}", modelRef == (OpenSessionView?.Model ?? layout.ChatModel), label, null, () =>
                {
                    RecentList.Touch(layout.RecentModels, modelRef, RecentList.MaxModels);
                    if (OpenSessionView is { } open) board?.SetModel(open.Id, modelRef);
                    else layout.ChatModel = modelRef;
                    save();
                    PaintComposer();
                    modelFlyout?.Hide();
                }));
        }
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
