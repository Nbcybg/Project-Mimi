using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Mimi.Core.Desktop;

namespace Mimi.App.Views;

/// <summary>
/// The Files tab follows the disk (the rest of the window is Workspace.cs): a watcher on the root only marks
/// the folders that changed, and one short timer updates those folders of the tree on the UI thread without
/// rebuilding it, so what the person opened stays open.
/// </summary>
internal sealed partial class Workspace
{
    /// <summary>More folders than this waiting at once: one pass over the tree is cheaper than that many small updates.</summary>
    private const int MaxMarkedFolders = 200;
    private static readonly TimeSpan WatchDelay = TimeSpan.FromMilliseconds(400);

    private FileSystemWatcher? watcher;
    private DispatcherQueueTimer? watchTimer;
    private readonly HashSet<string> changedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Watches the root ShowRoot just showed. A different root restarts the watcher; the same one (a filter
    /// change redraws the tree) keeps it. A root that cannot be watched leaves the tab as it was.
    /// </summary>
    private void WatchRoot()
    {
        changedFolders.Clear();
        watchTimer?.Stop();
        if (watcher is not null && SameFolder(watcher.Path, root)) return;
        StopWatching();
        if (!Directory.Exists(root)) return;
        try
        {
            var watching = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
            };
            watching.Created += (_, args) => Mark(watching.Path, args.FullPath);
            watching.Deleted += (_, args) => Mark(watching.Path, args.FullPath);
            watching.Changed += (_, args) => Mark(watching.Path, args.FullPath);
            watching.Renamed += (_, args) =>
            {
                Mark(watching.Path, args.OldFullPath);
                Mark(watching.Path, args.FullPath);
            };
            // The events overflowed their buffer: some are lost, so every loaded folder is read again.
            watching.Error += (_, _) => DispatcherQueue.TryEnqueue(RefreshAllFolders);
            watching.EnableRaisingEvents = true;
            watcher = watching;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Network folders, refused folders, folders that went away: no live tree, but Reload still works.
            watcher = null;
        }
    }

    /// <summary>Ends the watcher and its timer (the window is closing).</summary>
    private void StopWatching()
    {
        watcher?.Dispose();
        watcher = null;
        watchTimer?.Stop();
        changedFolders.Clear();
    }

    /// <summary>
    /// An event of the watcher, on its own thread: the changed item's parent folder is noted, and the disk is
    /// read later on the UI thread (the timer waits for the burst to end).
    /// </summary>
    private void Mark(string top, string path)
    {
        if (System.IO.Path.GetDirectoryName(path) is not { } folder) return;
        // The folder is what is compared, so a change to node_modules itself (created in the root) still shows it.
        // Only what is below the root counts: a root that itself lies in node_modules is still followed.
        if (FileTreeChanges.Ignored(System.IO.Path.GetRelativePath(top, folder))) return;
        DispatcherQueue.TryEnqueue(() => MarkChanged(folder));
    }

    private void MarkChanged(string folder)
    {
        if (watcher is null) return; // an event that was still on its way when the window closed
        changedFolders.Add(folder);
        if (changedFolders.Count > MaxMarkedFolders)
        {
            RefreshAllFolders();
            return;
        }
        ArmWatchTimer();
    }

    /// <summary>One timer for every event: each event pushes the update 400 ms further, so a burst is read once.</summary>
    private void ArmWatchTimer()
    {
        if (watchTimer is null)
        {
            watchTimer = DispatcherQueue.CreateTimer();
            watchTimer.Interval = WatchDelay;
            watchTimer.IsRepeating = false;
            watchTimer.Tick += (_, _) => ApplyChangedFolders();
        }
        watchTimer.Stop();
        watchTimer.Start();
    }

    private void ApplyChangedFolders()
    {
        var folders = changedFolders.ToList();
        changedFolders.Clear();
        foreach (var folder in folders)
        {
            if (FindLoadedFolder(folder) is { } node) UpdateFolder(node);
        }
    }

    /// <summary>Events were lost or too many folders wait: reads every folder the tree has loaded again.</summary>
    private void RefreshAllFolders()
    {
        if (watcher is null) return;
        changedFolders.Clear();
        watchTimer?.Stop();
        foreach (var node in LoadedFolders().ToList()) UpdateFolder(node);
    }

    /// <summary>Every folder whose children the tree has read, root first.</summary>
    private IEnumerable<TreeViewNode> LoadedFolders()
    {
        var queue = new Queue<TreeViewNode>(tree.RootNodes);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node.Content is not Entry { Dir: true }) continue;
            if (!node.HasUnrealizedChildren) yield return node;
            foreach (var child in node.Children) queue.Enqueue(child);
        }
    }

    private TreeViewNode? FindLoadedFolder(string path) =>
        LoadedFolders().FirstOrDefault(node => node.Content is Entry entry && SameFolder(entry.Path, path));

    /// <summary>
    /// Brings one loaded folder up to date with the disk without rebuilding it: only the children that
    /// appeared or went are added or taken out, and a folder the person expanded stays expanded.
    /// </summary>
    private void UpdateFolder(TreeViewNode node)
    {
        if (node.Content is not Entry { Dir: true } entry || node.HasUnrealizedChildren) return;
        List<Entry> now;
        try
        {
            now = ReadEntries(entry.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return; // gone or unreadable: its parent's update takes it out, or Reload does
        }
        var before = node.Children.Select(child => child.Content).OfType<Entry>().Select(item => new TreeChild(item.Name, item.Dir)).ToList();
        var diff = FileTreeChanges.Diff(before, now.Select(item => new TreeChild(item.Name, item.Dir)));
        // The root of an empty project has nothing to unfold; its first file must not arrive in a folded folder.
        var expanded = node.IsExpanded || (before.Count == 0 && tree.RootNodes.Contains(node));
        foreach (var removal in diff.Removals) node.Children.RemoveAt(removal.Index);
        foreach (var insert in diff.Inserts)
        {
            var item = now[insert.Index];
            node.Children.Insert(insert.Index, new TreeViewNode { Content = item, HasUnrealizedChildren = item.Dir });
        }
        // Taking the last child out can fold a node; the person had it open, so it opens again.
        if (expanded && !node.IsExpanded) node.IsExpanded = true;
    }

    /// <summary>Two spellings of one folder (a trailing separator, a relative path, another case) compare equal.</summary>
    private static bool SameFolder(string a, string b)
    {
        try
        {
            return string.Equals(
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(a)),
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            return false;
        }
    }
}
