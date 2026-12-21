using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.App.Controls;
using Mimi.Core.Hub;
using Mimi.Core;

namespace Mimi.App.Views;

/// <summary>
/// An agent's folder and command settings. A new agent gets its own folder unless the user
/// chooses otherwise here. An existing shared agent moves only from the preview here (inside the form: a ContentDialog
/// cannot open another), which says what would stop working before anything changes.
/// </summary>
public sealed partial class ManagePage
{
    private static bool? Flag(JsonObject agent, string key) => agent[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private FrameworkElement AgentFolders(JsonObject agent)
    {
        var body = new StackPanel { Spacing = 8 };
        var warning = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush("MimiBadBrush") };
        var shell = new ComboBox { Header = Loc.T("page.running_commands_shell"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(shell, "AgentShellPolicy");
        foreach (var (value, label) in WorkspaceText.ShellChoices) shell.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        var chosenShell = agent.Str("shellPolicy") is "off" or "ask" or "normal" ? agent.Str("shellPolicy") : "default";
        shell.SelectedItem = shell.Items.OfType<ComboBoxItem>().First(item => (string)item.Tag == chosenShell);
        void Warn()
        {
            warning.Text = WorkspaceText.ShellWarning(Flag(agent, "privateWorkspace") == true, chosenShell);
            warning.Visibility = warning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        shell.SelectionChanged += (_, _) =>
        {
            if (shell.SelectedItem is not ComboBoxItem item) return;
            chosenShell = (string)item.Tag;
            agent["shellPolicy"] = chosenShell;
            Warn();
        };

        var access = FolderAccess(agent);
        var existing = Flag(agent, "privateWorkspace");
        if (existing is null)
        {
            // A new agent: its own folder unless the user picks all folders here. No key = its own.
            var folder = new ComboBox { Header = Loc.T("page.folder"), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(folder, "AgentOwnFolder");
            folder.Items.Add(new ComboBoxItem { Content = Loc.T("page.its_own_folder_default"), Tag = "private" });
            folder.Items.Add(new ComboBoxItem { Content = Loc.T("page.use_all_allowed_folders"), Tag = "shared" });
            folder.SelectedIndex = 0;
            folder.SelectionChanged += (_, _) =>
            {
                var shared = (folder.SelectedItem as ComboBoxItem)?.Tag as string == "shared";
                if (shared) agent["privateWorkspace"] = false;
                else agent.Remove("privateWorkspace");
                access.Visibility = shared ? Visibility.Collapsed : Visibility.Visible;
                Warn();
            };
            body.Children.Add(folder);
            body.Children.Add(Ui.Hint(WorkspaceText.NewAgentHint));
            body.Children.Add(access);
        }
        else if (existing == true)
        {
            var own = new ToggleSwitch { Header = Loc.T("page.its_own_folder"), IsOn = true, OnContent = Loc.T("page.isolated"), OffContent = Loc.T("page.use_all_allowed_folders_relative_paths") };
            AutomationProperties.SetAutomationId(own, "AgentOwnFolder");
            own.Toggled += (_, _) =>
            {
                agent["privateWorkspace"] = own.IsOn;
                access.Visibility = own.IsOn ? Visibility.Visible : Visibility.Collapsed;
                Warn();
            };
            body.Children.Add(own);
            body.Children.Add(access);
        }
        else
        {
            body.Children.Add(new TextBlock { Text = Loc.T("page.folder_uses_all_allowed_folders"), FontSize = 13 });
            // Chosen before looking, so the preview shows what still works with these.
            var accessFold = new Expander { Header = Loc.T("page.what_to_add_when_isolating_the"), Content = access, HorizontalAlignment = HorizontalAlignment.Stretch };
            Motion.Accordion(accessFold);
            body.Children.Add(accessFold);
            var preview = new StackPanel { Spacing = 8 };
            var open = Ui.Button(Loc.T("page.preview_isolating_the_folder"), () => _ = ShowWorkspacePreview(agent, chosenShell, preview), "", "AgentFolderPreview");
            body.Children.Add(open);
            body.Children.Add(preview);
        }
        body.Children.Add(WorkingFolder(agent));
        body.Children.Add(Ui.Hint(WorkspaceText.FolderHint));
        if (WorkspaceText.OffTools(agent) is { Length: > 0 } off) body.Children.Add(Ui.Pill(off, "Warn"));
        body.Children.Add(shell);
        body.Children.Add(warning);
        Warn();
        return body;
    }

    /// <summary>Where relative paths start, private or not. Required for the agents made to work on a folder.</summary>
    private static TextBox WorkingFolder(JsonObject agent)
    {
        var box = new TextBox { Header = WorkspaceText.WorkingFolderLabel(agent.Str("requiresFolder")), FontSize = 12, PlaceholderText = Loc.T("page.full_path_empty_none"), Text = agent.Str("workingFolder") };
        AutomationProperties.SetAutomationId(box, "AgentWorkingFolder");
        // Written only when changed: drawing the box is not an edit.
        box.TextChanged += (_, _) =>
        {
            if (box.Text.Trim() != agent.Str("workingFolder")) agent["workingFolder"] = box.Text.Trim();
        };
        return box;
    }

    /// <summary>What is added to a private folder: the shared folder (read only) and project folders.</summary>
    private FrameworkElement FolderAccess(JsonObject agent)
    {
        var body = new StackPanel { Spacing = 6 };
        var shared = new CheckBox { Content = Loc.T("page.can_read_the_shared_folder_read"), IsChecked = Flag(agent, "sharedFolderRead") == true, FontSize = 12 };
        AutomationProperties.SetAutomationId(shared, "AgentSharedRead");
        shared.Checked += (_, _) => agent["sharedFolderRead"] = true;
        shared.Unchecked += (_, _) => agent["sharedFolderRead"] = false;
        body.Children.Add(shared);
        TextBox Box(string header, string access, string id)
        {
            var box = new TextBox { Header = header, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 56, FontSize = 12, PlaceholderText = Loc.T("page.full_paths_one_folder_per_line") };
            AutomationProperties.SetAutomationId(box, id);
            box.Text = WorkspaceText.FolderLines(agent, access).Replace("\n", "\r");
            return box;
        }
        var write = Box(Loc.T("page.project_folders_read_and_write"), "write", "AgentFoldersWrite");
        var read = Box(Loc.T("page.project_folders_read_only"), "read", "AgentFoldersRead");
        // The boxes write only what the person changed: drawing them is not an edit.
        void Store()
        {
            var next = WorkspaceText.Folders(write.Text, read.Text);
            if (next.ToJsonString() != WorkspaceText.Folders(WorkspaceText.FolderLines(agent, "write"), WorkspaceText.FolderLines(agent, "read")).ToJsonString()) agent["folders"] = next;
        }
        write.TextChanged += (_, _) => Store();
        read.TextChanged += (_, _) => Store();
        body.Children.Add(write);
        body.Children.Add(read);
        body.Children.Add(Ui.Hint(Loc.T("page.must_be_inside_allowed_folders_of")));
        return body;
    }

    /// <summary>The access as the form has it now.</summary>
    private static (bool SharedRead, JsonArray Folders) ChosenAccess(JsonObject agent) =>
        (Flag(agent, "sharedFolderRead") == true, agent["folders"] is JsonArray folders ? (JsonArray)folders.DeepClone() : []);

    /// <summary>Asks what a move would change and draws it, with the files to copy and the button that does it.</summary>
    private async Task ShowWorkspacePreview(JsonObject agent, string shell, StackPanel panel)
    {
        var name = agent.Str("name");
        panel.Children.Clear();
        panel.Children.Add(Ui.Hint(Loc.T("page.checking_what_the_move_would_change")));
        // What is previewed is what is applied: changing a choice means previewing again.
        var (sharedRead, folders) = ChosenAccess(agent);
        JsonElement reply;
        try
        {
            reply = await session.Ask(WorkspaceText.PreviewFrame(name, shell, sharedRead, folders), "workspace-preview", "workspace-preview", timeout: TimeSpan.FromMinutes(1));
        }
        catch (Exception problem) when (problem is InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            panel.Children.Clear();
            panel.Children.Add(Ui.Hint(Loc.T("page.could_not_preview_older_servers_do", ("message", problem.Message))));
            return;
        }
        var preview = reply.At("preview");
        panel.Children.Clear();
        foreach (var (heading, lines) in WorkspaceText.Sections(preview))
        {
            panel.Children.Add(Ui.Section(heading));
            panel.Children.Add(Ui.Mono(string.Join("\n", lines)));
        }
        // The warning follows the policy the preview was worked out for.
        if (WorkspaceText.ShellWarning(true, preview.S("shell")) is { Length: > 0 } caution) panel.Children.Add(Ui.Pill(caution, "Warn"));
        if (!WorkspaceText.CanApply(preview)) return;
        var files = WorkspaceText.Files(preview);
        var checks = new List<CheckBox>();
        panel.Children.Add(Ui.Section(files.Count > 0 ? Loc.T("page.files_used_before_choose_which_to") : Loc.T("page.no_files_this_agent_used_were")));
        var listed = new StackPanel { Spacing = 0 };
        foreach (var file in files)
        {
            var check = new CheckBox { Content = file, IsChecked = true, FontSize = 12 };
            checks.Add(check);
            listed.Children.Add(check);
        }
        panel.Children.Add(new ScrollViewer { Content = listed, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var outcome = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        Button apply = null!;
        apply = Ui.Button(Loc.T("page.move_this_agent_into_its_own"), async () =>
        {
            apply.IsEnabled = false;
            outcome.Text = Loc.T("page.copying_and_moving");
            try
            {
                var chosen = checks.Where(check => check.IsChecked == true).Select(check => (string)check.Content);
                var done = await session.Ask(WorkspaceText.MigrateFrame(name, shell, sharedRead, folders, chosen), "workspace-migrated", "workspace-migrate", timeout: TimeSpan.FromMinutes(5));
                var result = done.At("result");
                outcome.Text = WorkspaceText.Result(result);
                // The form still holds what it opened with: saving it must not undo the move.
                if (result.B("switched")) agent["privateWorkspace"] = true;
                else apply.IsEnabled = true;
            }
            catch (Exception problem) when (problem is InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                outcome.Text = Loc.T("page.could_not_move", ("message", problem.Message));
                apply.IsEnabled = true;
            }
        }, "pri", "AgentFolderApply");
        panel.Children.Add(apply);
        panel.Children.Add(outcome);
    }
}
