using System.Diagnostics;
using System.Text;

namespace Mimi.Core.Desktop;

/// <summary>What a git command printed. <c>Ok</c> is false when git said no (not a repository, for one) or took too long.</summary>
public sealed record GitResult(bool Ok, string Output, string Error);

/// <summary>
/// Runs git and reads what it prints. Both streams are read at the same time: outside a repository
/// <c>git diff</c> writes its whole help to the error stream, and a stream nobody reads fills up and stops git,
/// and with it whoever waits for git to end (the window froze that way).
/// </summary>
public static class GitRunner
{
    /// <summary>
    /// Looks at the files of a folder that may be anybody's (<c>status</c> or <c>diff</c>): no program that only the
    /// folder's own git settings name is started (file watcher, hooks, pager, external diff, text converter, content
    /// filter), nothing is downloaded, and file names come as they are instead of as numbers.
    /// </summary>
    public static async Task<GitResult> Look(string git, string folder, params string[] args)
    {
        // Listing the settings starts nothing.
        var filters = await Run(git, folder, ["config", "--includes", "--show-scope", "-z", "--get-regexp", @"^filter\."], noFetch: true).ConfigureAwait(false);
        var start = new List<string>(GitHistory.Safe);
        foreach (var key in GitHistory.FolderOnlyFilters(filters.Output))
        {
            // "-c" ends a name at its first "=", so this one could not be switched off.
            if (key.Contains('=')) return new GitResult(false, "", $"the setting {key} cannot be switched off");
            start.AddRange(["-c", key.EndsWith(".required", StringComparison.OrdinalIgnoreCase) ? $"{key}=false" : $"{key}="]);
        }
        if (args is ["diff", ..]) args = ["diff", "--no-ext-diff", "--no-textconv", "--ignore-submodules=dirty", .. args[1..]];
        else if (args is ["status", ..]) args = ["status", "--ignore-submodules=dirty", .. args[1..]];
        return await Run(git, folder, [.. start, .. args], noFetch: true).ConfigureAwait(false);
    }

    /// <param name="noFetch">Nothing may be downloaded, such as the missing files of a partial clone.</param>
    public static async Task<GitResult> Run(string git, string folder, IReadOnlyList<string> args, TimeSpan? limit = null, bool noFetch = false)
    {
        var start = new ProcessStartInfo(git)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Only looking: never hold the lock an agent's own git command needs.
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (noFetch)
        {
            start.Environment["GIT_NO_LAZY_FETCH"] = "1";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "none"; // for a git too old for the line above: no way to the network
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        using var stop = new CancellationTokenSource(limit ?? TimeSpan.FromSeconds(20));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(stop.Token);
            var error = process.StandardError.ReadToEndAsync(stop.Token);
            await Task.WhenAll(output, error).ConfigureAwait(false);
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            return new GitResult(process.ExitCode == 0, output.Result, error.Result);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ended) when (ended is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return new GitResult(false, "", "git took too long");
        }
    }
}
