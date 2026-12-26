using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;

namespace Mimi.App.Views;

/// <summary>
/// The list of every key the app answers to: opened by Ctrl+/ (and F1 on the Help page), the ☰ menu and
/// the Help page's button. Its rows come from <see cref="ShortcutCatalog"/>, grouped, in the language on
/// screen. One at a time, like every dialog of the window.
/// </summary>
internal static class ShortcutDialog
{
    private static bool open;

    public static async Task ShowAsync(XamlRoot root, bool ctrlEnterQueues)
    {
        if (open) return; // only one dialog can be open in a window
        open = true;
        try
        {
            var dialog = new ContentDialog
            {
                FlowDirection = Controls.LayoutDirection.Flow,
                XamlRoot = root,
                RequestedTheme = Theme.Element,
                Title = Loc.T("shortcuts.title"),
                Content = new ScrollViewer
                {
                    Content = Body(ctrlEnterQueues),
                    MaxHeight = 520,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                },
                CloseButtonText = Loc.T("common.close"),
            };
            AutomationProperties.SetAutomationId(dialog, "shortcuts-dialog");
            await dialog.ShowAsync();
        }
        catch (COMException)
        {
            // Another dialog is already open: the keys do nothing this time.
        }
        finally
        {
            open = false;
        }
    }

    private static FrameworkElement Body(bool ctrlEnterQueues)
    {
        var list = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var section in ShortcutCatalog.Sections(ctrlEnterQueues)) list.Children.Add(Section(section));
        return list;
    }

    private static FrameworkElement Section(ShortcutSection section)
    {
        var rows = new Grid { ColumnSpacing = 14, RowSpacing = 5, Margin = new Thickness(0, 4, 0, 0) };
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < section.Rows.Count; i++)
        {
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var keys = new TextBlock
            {
                Text = section.Rows[i].Keys,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FlowDirection = FlowDirection.LeftToRight,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var does = new TextBlock { Text = Loc.T(section.Rows[i].Text), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(keys, i);
            Grid.SetRow(does, i);
            Grid.SetColumn(does, 1);
            rows.Children.Add(keys);
            rows.Children.Add(does);
        }
        return new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = Loc.T(section.Title),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Theme.Brush("AccentText"),
                    Margin = new Thickness(0, 0, 0, 2),
                },
                rows,
            },
        };
    }
}
