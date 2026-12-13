using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mimi.App.Controls;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Chat;
using Mimi.Core.Desktop;
using Mimi.Core.Hub;

namespace Mimi.App.Views;

/// <summary>
/// What "/" and "@" open over the coding composer: "/" at the start lists the composer's commands and the skills (a skill
/// switched off in the extensions menu says so, and taking it switches it on); "@" lists the files of the project folder.
/// </summary>
internal sealed partial class Workspace
{
    private readonly SlashList slashList = new() { Margin = new Thickness(0, 0, 0, 4) };
    private Button? modelButton, effortButton, extensionsButton;
    private List<string> projectFiles = [];
    private string projectFilesRoot = "";
    private DateTime projectFilesAt;

    private void SetUpSlash()
    {
        slashList.Picked += PickSlash;
        composer.TextChanged += (_, _) => PaintSlash();
        composer.SelectionChanged += (_, _) => PaintSlash();
        composer.LostFocus += (_, _) => slashList.Hide();
    }

    /// <summary>True when the key belonged to the open list.</summary>
    private bool SlashKey(KeyRoutedEventArgs e)
    {
        // Ctrl+Enter still sends and Shift+Enter still makes a line while the list is up.
        if (Held(Windows.System.VirtualKey.Shift) || Held(Windows.System.VirtualKey.Control)) return false;
        return slashList.Key(e.Key);
    }

    private void PaintSlash()
    {
        if (composer.FocusState == FocusState.Unfocused) return;
        if (Mentions.SlashTyping(composer.Text, composer.SelectionStart) is { } command)
        {
            slashList.Show(SlashMenu.Filter(SlashChoices(), command));
            return;
        }
        if (SlashMenu.FileTyping(composer.Text, composer.SelectionStart) is { } file)
        {
            _ = ReadProjectFiles();
            slashList.Show(SlashMenu.Files(projectFiles, file.Typed));
            return;
        }
        slashList.Hide();
    }

    private List<SlashItem> SlashChoices()
    {
        SlashItem Command(string name, string words) => new(SlashKind.Command, name, words);
        var items = new List<SlashItem>
        {
            Command("new", Loc.T("slash.cmd_new")),
            Command("plan", Loc.T("slash.cmd_plan")),
            Command("build", Loc.T("slash.cmd_build")),
            Command("manual", Loc.T("slash.cmd_manual")),
            Command("auto", Loc.T("slash.cmd_auto")),
            Command("model", Loc.T("slash.cmd_model")),
            Command("effort", Loc.T("slash.cmd_effort")),
            Command("attach", Loc.T("slash.cmd_attach")),
            Command("folder", Loc.T("slash.cmd_folder")),
            Command("tools", Loc.T("slash.cmd_tools")),
        };
        foreach (var skill in lookups?.Items("skills") ?? [])
        {
            var name = skill.S("name");
            if (name.Length == 0) continue;
            var on = ExtensionChoice.IsOn(layout.OffExtensions, ExtensionChoice.Skill(name));
            items.Add(new(SlashKind.Skill, name, skill.S("description"), on, Loc.T(on ? "slash.ready" : "slash.off")));
        }
        return items;
    }

    private void PickSlash(SlashItem item)
    {
        if (item.Kind == SlashKind.File)
        {
            if (SlashMenu.FileTyping(composer.Text, composer.SelectionStart) is not { } typed) return;
            // A path with a space goes in quotes, without the "@", so it is read as one name.
            var spaced = item.Name.Contains(' ');
            var from = spaced ? typed.Start - 1 : typed.Start;
            var put = (spaced ? $"\"{item.Name}\"" : item.Name) + " ";
            composer.Text = composer.Text[..from] + put + composer.Text[composer.SelectionStart..];
            composer.Select(from + put.Length, 0);
            return;
        }
        if (item.Kind == SlashKind.Skill)
        {
            if (!item.Ready)
            {
                ExtensionChoice.Toggle(layout.OffExtensions, ExtensionChoice.Skill(item.Name));
                save();
            }
            var (text, caret) = Mentions.SlashApply(composer.Text, composer.SelectionStart, item.Name);
            composer.Text = text;
            composer.Select(caret, 0);
            return;
        }
        composer.Text = "";
        switch (item.Name)
        {
            case "new": NewSession(); break;
            case "plan": _ = ChooseMode(ChatModes.Plan); break;
            case "build": _ = ChooseMode(ChatModes.Build); break;
            case "manual": _ = ChooseMode(ChatModes.Manual); break;
            case "auto": _ = ChooseMode(ChatModes.Auto); break;
            case "model": Open(modelButton); break;
            case "effort": Open(effortButton); break;
            case "attach": _ = AttachFiles(); break;
            case "folder": _ = ChooseRoot(); break;
            case "tools": Open(extensionsButton); break;
        }

        static void Open(Button? button) => button?.Flyout?.ShowAt(button);
    }

    /// <summary>The project's files for "@", read off the window's thread and kept for half a minute.</summary>
    private async Task ReadProjectFiles()
    {
        var folder = root;
        if (folder == projectFilesRoot && DateTime.UtcNow - projectFilesAt < TimeSpan.FromSeconds(30)) return;
        projectFilesRoot = folder;
        projectFilesAt = DateTime.UtcNow;
        var found = await Task.Run(() =>
        {
            try
            {
                return FolderFiles.Under(folder, 20000)
                    .Where(path => !path.Split('/', '\\').Any(part => part is ".git" or "node_modules" or "bin" or "obj"))
                    .Take(5000).ToList();
            }
            catch (Exception)
            {
                return [];
            }
        });
        if (folder != root) return;
        projectFiles = found;
        PaintSlash();
    }
}
