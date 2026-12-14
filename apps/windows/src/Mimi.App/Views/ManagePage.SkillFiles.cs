using System.IO.Compression;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mimi.Core;
using Mimi.Core.Hub;
using Windows.Storage.Pickers;

namespace Mimi.App.Views;

/// <summary>A skill's bundled files (the Claude folder format) and importing a skill folder from this PC.</summary>
public sealed partial class ManagePage
{
    private const long SkillFolderLimit = 32 * 1024 * 1024;

    /// <summary>The files of one skill; a skill of the person's own can gain and lose them here.</summary>
    private FrameworkElement SkillFiles(EntityList list, string name, JsonElement item)
    {
        var own = !item.B("builtin") && item.S("mcpServer").Length == 0;
        var box = new StackPanel { Spacing = 4 };
        var header = new TextBlock { FontSize = 12, Foreground = Brush("MimiMutedBrush"), TextWrapping = TextWrapping.Wrap };
        var rows = new StackPanel { Spacing = 2 };
        var problem = new TextBlock { FontSize = 12, Foreground = Brush("MimiBadBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        box.Children.Add(header);
        box.Children.Add(rows);

        static string Route(string skill, string file) => $"/api/skill-file/{Uri.EscapeDataString(skill)}?path={Uri.EscapeDataString(file)}";

        async Task Send(HttpMethod method, string file, Stream? body)
        {
            problem.Visibility = Visibility.Collapsed;
            try
            {
                var reply = await session.Api.SendBody(method, Route(name, file), body);
                Show([.. reply.A("files").Select(entry => entry.GetString() ?? "")]);
                list.Refresh();
            }
            catch (Exception failure)
            {
                problem.Text = failure.Message;
                problem.Visibility = Visibility.Visible;
            }
        }

        void Show(IReadOnlyList<string> files)
        {
            header.Text = Loc.T("page.files_in_the_skills_folder_file", ("count", files.Count));
            rows.Children.Clear();
            foreach (var file in files)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = $"· {file}", FontSize = 12, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("MimiInkBrush") });
                if (own)
                {
                    var remove = new Button { Content = Loc.T("common.delete"), FontSize = 12, Style = (Style)Application.Current.Resources["MimiGhostButton"], Padding = new Thickness(8, 2, 8, 2) };
                    AutomationProperties.SetName(remove, Loc.T("page.remove_file", ("file", file)));
                    remove.Click += async (_, _) => await Send(HttpMethod.Delete, file, null);
                    Grid.SetColumn(remove, 1);
                    row.Children.Add(remove);
                }
                rows.Children.Add(row);
            }
        }

        Show([.. item.A("files").Select(entry => entry.GetString() ?? "")]);
        if (!own) return box;

        var add = new Button { Content = Loc.T("page.add_reference_file"), Style = (Style)Application.Current.Resources["MimiGhostButton"] };
        AutomationProperties.SetAutomationId(add, "skill-add-file");
        add.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
            picker.FileTypeFilter.Add("*");
            foreach (var file in await picker.PickMultipleFilesAsync())
            {
                await using var stream = await file.OpenStreamForReadAsync();
                await Send(HttpMethod.Post, $"references/{file.Name}", stream);
            }
        };
        box.Children.Add(add);
        box.Children.Add(problem);
        return box;
    }

    /// <summary>
    /// A skill folder on this PC, or a folder holding several (where <c>npx skills add</c> and Claude put them,
    /// <c>.claude/skills</c>): each is zipped here and goes up the way a picked .zip does.
    /// </summary>
    private async Task ImportSkillFolder(EntityList list)
    {
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window());
        picker.FileTypeFilter.Add("*");
        if (await picker.PickSingleFolderAsync() is not { } picked) return;
        list.Error = "";
        var folders = File.Exists(Path.Combine(picked.Path, "SKILL.md"))
            ? [picked.Path]
            : Directory.GetDirectories(picked.Path).Where(folder => File.Exists(Path.Combine(folder, "SKILL.md"))).ToList();
        if (folders.Count == 0)
        {
            list.Error = Loc.T("page.no_skill_md_in_folder");
            return;
        }
        var names = folders.Select(folder => Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))).ToList();
        var clash = names.Where(name => list.Rows.Any(row => row.Id == name)).ToList();
        if (clash.Count > 0 && !await Confirm(Loc.T("page.skills_with_the_same_names_will", ("list", string.Join(", ", clash))))) return;
        list.Note = Loc.T("page.importing");
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var folder in folders)
        {
            try
            {
                if (new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) > SkillFolderLimit)
                    throw new InvalidOperationException(Loc.T("page.skill_folder_too_big", ("limit", SkillFolderLimit / 1024 / 1024)));
                using var zip = new MemoryStream();
                ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Optimal, includeBaseDirectory: true);
                zip.Position = 0;
                var reply = await session.Api.SendBody(HttpMethod.Post, "/api/skill-archive", zip, "application/zip");
                done.Add(reply.S("name"));
            }
            catch (Exception failure)
            {
                failed.Add($"{Path.GetFileName(folder)}: {failure.Message}");
            }
        }
        list.Note = done.Count > 0 ? Loc.T("page.imported_skill_s", ("count", done.Count)) : "";
        list.Error = string.Join(" · ", failed);
        list.Refresh();
    }
}
