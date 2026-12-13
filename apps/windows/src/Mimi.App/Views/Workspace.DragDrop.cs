using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mimi.App.Services;
using Mimi.Core;
using Mimi.Core.Desktop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Mimi.App.Views;

/// <summary>
/// Files in and out by dragging: from Explorer onto the chat (their paths go into the message) or onto the file
/// tree (they are copied into that folder), and from the tree out to Explorer or into the message.
/// </summary>
internal sealed partial class Workspace
{
    /// <summary>Dropping files anywhere on the chat names them in the message, as the composer's "+" does.</summary>
    private void DropOnChat(FrameworkElement zone)
    {
        zone.AllowDrop = true;
        // The text box would refuse files itself and the drop would never reach the zone.
        composer.AllowDrop = false;
        zone.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Loc.T("workspace.drop_to_attach");
            e.Handled = true;
        };
        zone.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var items = await e.DataView.GetStorageItemsAsync();
            NameInComposer(items.Select(item => item.Path).Where(path => path.Length > 0));
        };
    }

    private void NameInComposer(IEnumerable<string> paths)
    {
        var names = string.Join(" ", paths.Select(path => path.Contains(' ') ? $"\"{path}\"" : path));
        if (names.Length == 0) return;
        var before = composer.Text.TrimEnd();
        composer.Text = (before.Length > 0 ? before + "\n" : "") + names + " ";
        composer.Focus(FocusState.Programmatic);
        composer.SelectionStart = composer.Text.Length;
    }

    /// <summary>The tree gives files out (drag to Explorer) and takes them in (copied into the folder under the pointer).</summary>
    private void DragFiles(FrameworkElement pane)
    {
        tree.CanDragItems = true;
        tree.DragItemsStarting += (_, args) =>
        {
            var paths = args.Items.Select(item => (item as TreeViewNode)?.Content ?? item).OfType<Entry>().Select(entry => entry.Path).ToList();
            if (paths.Count == 0)
            {
                args.Cancel = true;
                return;
            }
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.Data.SetText(string.Join(" ", paths.Select(path => path.Contains(' ') ? $"\"{path}\"" : path)));
            // Asked for only if it is dropped somewhere that takes files.
            args.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    var items = new List<IStorageItem>();
                    foreach (var path in paths)
                    {
                        items.Add(Directory.Exists(path) ? await StorageFolder.GetFolderFromPathAsync(path) : await StorageFile.GetFileFromPathAsync(path));
                    }
                    request.SetData(items);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // The file went away between picking it up and dropping it: nothing is given.
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };
        pane.AllowDrop = true;
        pane.DragOver += (_, e) =>
        {
            // A drag out of the tree itself also carries files; only what comes from elsewhere is copied in.
            if (e.DataView.Contains(StandardDataFormats.Text) || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Loc.T("workspace.drop_to_copy", ("folder", FolderName(DropFolder(e))));
            e.Handled = true;
        };
        pane.Drop += async (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.Text) || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var folder = DropFolder(e);
            var sources = (await e.DataView.GetStorageItemsAsync()).Select(item => item.Path).Where(path => path.Length > 0).ToList();
            try
            {
                var target = Inside(folder);
                await Task.Run(() =>
                {
                    foreach (var source in sources) FileDrop.CopyInto(source, target);
                });
                saved.Text = Loc.T("workspace.dropped_count", ("count", sources.Count), ("folder", FolderName(target)));
                saved.Foreground = Theme.Brush("Ok");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                saved.Text = Loc.T("common.could_not_save", ("refused", error.Message));
                saved.Foreground = Theme.Brush("Bad");
            }
            ShowRoot();
        };
    }

    /// <summary>The folder a drop goes into: the one under the pointer, a file's own folder, else the project.</summary>
    private string DropFolder(DragEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is TreeViewItem item && tree.NodeFromContainer(item)?.Content is Entry entry)
            {
                return entry.Dir ? entry.Path : System.IO.Path.GetDirectoryName(entry.Path) ?? root;
            }
        }
        return root;
    }
}
