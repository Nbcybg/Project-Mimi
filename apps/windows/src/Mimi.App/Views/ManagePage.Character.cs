using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core.Hub;
using Mimi.Core;

namespace Mimi.App.Views;

public sealed partial class ManagePage
{
    /// <summary>
    /// The agent's 3D character (feature-vrm.js panel): the model with its Mixamo motions — play one (looped or
    /// once), stop, delete one — and which motion it plays while it stands (idleMotion, saved with the agent).
    /// </summary>
    private async Task Character(EntityList list, JsonElement agent)
    {
        var name = agent.S("name");
        var e = Uri.EscapeDataString(name);
        // A portrait window cannot hold preview beside the motions (300 + 240 + spacing): stack them there.
        var narrow = (XamlRoot?.Size.Width ?? 800) < 700;
        var preview = new VrmView(() => session.Api, ModelCache) { Width = narrow ? 260 : 300, Height = narrow ? 330 : 380 };
        var status = Ui.Hint(Loc.T("page.loading_the_model"));
        AutomationProperties.SetAutomationId(status, "CharacterStatus");
        var motions = agent.A("motions").Where(motion => motion.S("name").Length > 0).Select(motion => (Name: motion.S("name"), Path: $"/api/agent-motion/{e}/{Uri.EscapeDataString(motion.S("name"))}?v={motion.S("version")}")).ToList();
        var idle = agent.S("idleMotion");
        var loop = new CheckBox { Content = Loc.T("page.loop"), IsChecked = true };
        var buttons = new StackPanel { Spacing = 4 };
        var idleBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(idleBox, Loc.T("page.idle_motion"));
        idleBox.Items.Add(new ComboBoxItem { Content = Loc.T("page.none_gentle_breathing"), Tag = "" });
        foreach (var motion in motions) idleBox.Items.Add(new ComboBoxItem { Content = motion.Name, Tag = motion.Name });
        idleBox.SelectedItem = idleBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == idle) ?? idleBox.Items[0];

        preview.StateChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            status.Text = preview.State switch
            {
                "ready" => motions.Count == 0 ? Loc.T("page.no_motions_yet_add_one_mixamo") : Loc.T("page.loading_motions"),
                "failed" => Loc.T("page.cannot_show_the_model_no_webview2"),
                _ => status.Text,
            };
        });
        preview.MotionsLoaded += (loaded, failed) => DispatcherQueue.TryEnqueue(() =>
        {
            status.Text = failed.Count == 0 ? Loc.T("page.motion_s_ready", ("count", loaded.Count)) : Loc.T("page.motion_s_ready_unusable", ("count", loaded.Count), ("list", string.Join(", ", failed.Select(entry => $"{entry.Name} ({entry.Message})"))));
            foreach (var button in buttons.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>()).Where(button => button.Tag is string))
            {
                button.IsEnabled = loaded.Contains((string)button.Tag);
            }
        });
        preview.Playing += playing => DispatcherQueue.TryEnqueue(() =>
        {
            if (playing is not null) status.Text = Loc.T("page.playing", ("playing", playing));
        });

        foreach (var motion in motions)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var play = new Button { Content = $"▶ {motion.Name}", Tag = motion.Name, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsEnabled = false };
            AutomationProperties.SetName(play, Loc.T("page.play_motion", ("name", motion.Name)));
            play.Click += (_, _) => preview.Play(motion.Name, loop.IsChecked == true);
            var remove = Ui.IconButton(Ui.GlyphCancel, async () =>
            {
                try
                {
                    await session.Api.SendBody(HttpMethod.Delete, $"/api/agent-motion/{e}/{Uri.EscapeDataString(motion.Name)}");
                    buttons.Children.Remove(row);
                    status.Text = Loc.T("page.motion_deleted", ("name", motion.Name));
                    list.Refresh();
                }
                catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
                {
                    status.Text = Loc.T("page.could_not_delete", ("message", error.Message));
                }
            }, Loc.T("page.delete_motion", ("name", motion.Name)), Loc.T("page.delete_this_motion"), size: 34);
            Grid.SetColumn(remove, 1);
            row.Children.Add(play);
            row.Children.Add(remove);
            buttons.Children.Add(row);
        }

        var side = new StackPanel { Spacing = 8, Width = narrow ? double.NaN : 240 };
        side.Children.Add(Ui.Section(Loc.T("page.motions_mixamo")));
        side.Children.Add(buttons);
        side.Children.Add(Ui.Row(6, loop, Ui.Button(Loc.T("page.stop"), () => preview.Play(null), "ghost")));
        side.Children.Add(Ui.Field(Loc.T("page.idle_motion_on_the_chat_screen"), idleBox, Loc.T("page.loops_while_the_character_stands_on")));
        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(new Border { Child = preview, Background = Theme.Brush("Raised"), CornerRadius = new CornerRadius(12) });
        left.Children.Add(status);
        FrameworkElement body;
        if (narrow)
        {
            body = new StackPanel { Spacing = 16, Children = { left, side } };
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(side, 1);
            grid.Children.Add(left);
            grid.Children.Add(side);
            body = grid;
        }

        preview.Show($"/api/agent-model/{e}?v={agent.S("model")}");
        preview.Motions(motions, idle.Length > 0 ? idle : null);
        idleBox.SelectionChanged += (_, _) => preview.Motions(motions, idleBox.SelectedItem is ComboBoxItem { Tag: string { Length: > 0 } chosen } ? chosen : null);

        var dialog = new ContentDialog
        {
            FlowDirection = LayoutDirection.Flow,
            Title = Loc.T("page.s_3d_character", ("agent", (agent.S("displayName") is { Length: > 0 } shown ? shown : name))),
            Content = body,
            PrimaryButtonText = Loc.T("page.save_idle_motion"),
            CloseButtonText = Loc.T("common.close"),
            DefaultButton = ContentDialogButton.Close,
        };
        var result = await ShowDialog(dialog);
        preview.Hide();
        preview.Release(); // WP4: the dialog's WebView2 goes with the dialog, not with the app
        if (result != ContentDialogResult.Primary) return;
        var chosenIdle = idleBox.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : "";
        if (chosenIdle == idle) return;
        var edited = agent.Obj();
        edited["idleMotion"] = chosenIdle.Length > 0 ? chosenIdle : null;
        list.Save(edited, name);
    }
}
