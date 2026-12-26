using System.Globalization;

namespace Mimi.Core.Desktop;

/// <summary>What a name on a commit is.</summary>
public enum GitRefKind
{
    Branch,
    Remote,
    Tag,
}

public sealed record GitRef(GitRefKind Kind, string Name);

/// <summary>One commit of the history list. <c>When</c> is the commit time, the one the list is ordered by.</summary>
public sealed record GitCommit(string Hash, IReadOnlyList<string> Parents, string Author, DateTimeOffset When, string Subject, IReadOnlyList<GitRef> Refs)
{
    public string Short => Hash.Length > 7 ? Hash[..7] : Hash;
}

public enum GitHistoryState
{
    Ok,
    NoGit,
    NotRepository,
    NoCommits,
    Failed,
}

/// <summary>The newest commits of a folder's repository and where the folder stands in them.</summary>
public sealed record GitHistoryPage(GitHistoryState State)
{
    public IReadOnlyList<GitCommit> Commits { get; init; } = [];
    /// <summary>There are older commits than these.</summary>
    public bool HasMore { get; init; }
    /// <summary>The commit the folder is on; empty on a branch with no commit yet.</summary>
    public string Head { get; init; } = "";
    /// <summary>The branch the folder is on; empty when HEAD is detached.</summary>
    public string Branch { get; init; } = "";
    /// <summary>Files with changes that are not committed.</summary>
    public int Uncommitted { get; init; }
    /// <summary>A shallow clone: the history stops early.</summary>
    public bool Shallow { get; init; }
    public string Error { get; init; } = "";
}

/// <summary>A file a commit changed: git's letter (A, M, D, R, C, T), and the lines added and removed (null for a binary file).</summary>
public sealed record GitFileChange(char Status, string Path, string? OldPath, int? Added, int? Removed);

public sealed record GitCommitDetail(bool Ok, string Message, IReadOnlyList<GitFileChange> Files, string Error);

/// <summary>
/// Reads a repository's history for the Workspace's "Git history" tab. It only looks: nothing is checked out, written
/// or fetched. The folder may be anybody's, so no program its own git settings name is run (pager, hooks, external
/// diff, textconv, signature check, file watcher, filters) and nothing is downloaded.
/// </summary>
public static class GitHistory
{
    public const int PageSize = 200;

    /// <summary>A diff longer than this is cut: the box that shows it cannot take much more.</summary>
    public const int MaxDiff = 30_000;

    internal static readonly string[] Safe =
        ["--no-pager", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null", "-c", "core.quotePath=false"];

    private static Task<GitResult> Run(string git, string folder, params string[] args) =>
        GitRunner.Run(git, folder, [.. Safe, .. args], TimeSpan.FromSeconds(30), noFetch: true);

    /// <summary>The newest <paramref name="count"/> commits, of every branch and tag or of the checked-out one only.</summary>
    public static async Task<GitHistoryPage> Load(string? git, string folder, bool allBranches, int count = PageSize)
    {
        if (git is null) return new GitHistoryPage(GitHistoryState.NoGit);
        if (!Directory.Exists(folder)) return new GitHistoryPage(GitHistoryState.NotRepository);
        var about = await Run(git, folder, "rev-parse", "--is-inside-work-tree", "--is-shallow-repository").ConfigureAwait(false);
        if (!about.Ok)
        {
            return about.Error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                ? new GitHistoryPage(GitHistoryState.NotRepository)
                : new GitHistoryPage(GitHistoryState.Failed) { Error = FirstLine(about.Error) };
        }
        var answers = about.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var hasFiles = answers.Length > 0 && answers[0] == "true";
        var shallow = answers.Length > 1 && answers[1] == "true";

        var headAnswer = await Run(git, folder, "rev-parse", "--verify", "-q", "HEAD").ConfigureAwait(false);
        var head = headAnswer.Ok ? headAnswer.Output.Trim() : "";
        var branchAnswer = await Run(git, folder, "symbolic-ref", "-q", "HEAD").ConfigureAwait(false);
        var branch = branchAnswer.Ok ? Strip(branchAnswer.Output.Trim(), "refs/heads/") : "";
        var uncommitted = hasFiles ? await CountUncommitted(git, folder).ConfigureAwait(false) : 0;
        var page = new GitHistoryPage(GitHistoryState.Ok) { Head = head, Branch = branch, Uncommitted = uncommitted, Shallow = shallow };

        if (head.Length == 0)
        {
            // An unborn branch. Other branches may still have commits.
            if (!allBranches) return page with { State = GitHistoryState.NoCommits };
            var any = await Run(git, folder, "for-each-ref", "--count=1", "refs/heads", "refs/remotes", "refs/tags").ConfigureAwait(false);
            if (any.Ok && any.Output.Trim().Length == 0) return page with { State = GitHistoryState.NoCommits };
        }

        var args = new List<string>
        {
            "log", "--date-order", "--decorate=full", "--no-show-signature", "--no-color", "--encoding=UTF-8", "-z",
            "--format=%H%x00%P%x00%an%x00%ct%x00%D%x00%s", $"--max-count={Math.Max(1, count) + 1}",
        };
        // Not --all: that also walks stashes and notes, which are not branches.
        if (allBranches) args.AddRange(["--branches", "--remotes", "--tags"]);
        if (head.Length > 0) args.Add("HEAD");
        args.Add("--");
        var log = await Run(git, folder, [.. args]).ConfigureAwait(false);
        if (!log.Ok) return page with { State = GitHistoryState.Failed, Error = FirstLine(log.Error) };
        var commits = ParseLog(log.Output);
        if (commits.Count == 0) return page with { State = GitHistoryState.NoCommits };
        var more = commits.Count > count;
        if (more) commits.RemoveRange(count, commits.Count - count);
        return page with { Commits = commits, HasMore = more };
    }

    /// <summary>A commit's whole message and its files, against its first parent (so a merge shows what it brought in).</summary>
    public static async Task<GitCommitDetail> Detail(string git, string folder, GitCommit commit)
    {
        if (!IsHash(commit.Hash) || !commit.Parents.All(IsHash)) return new GitCommitDetail(false, "", [], "not a commit");
        var message = await Run(git, folder, "log", "--max-count=1", "--no-show-signature", "--no-color", "--encoding=UTF-8", "--format=%B", commit.Hash, "--").ConfigureAwait(false);
        if (!message.Ok) return new GitCommitDetail(false, "", [], FirstLine(message.Error));
        var names = await Run(git, folder, [.. Compare(commit), "--name-status", "-z", .. Trees(commit), "--"]).ConfigureAwait(false);
        var counts = await Run(git, folder, [.. Compare(commit), "--numstat", "-z", .. Trees(commit), "--"]).ConfigureAwait(false);
        var text = message.Output.TrimEnd();
        return names.Ok && counts.Ok
            ? new GitCommitDetail(true, text, ParseFiles(names.Output, counts.Output), "")
            : new GitCommitDetail(false, text, [], FirstLine(names.Ok ? counts.Error : names.Error));
    }

    /// <summary>What a commit changed in one of its files, as git's diff text.</summary>
    public static async Task<string> Diff(string git, string folder, GitCommit commit, GitFileChange file)
    {
        if (!IsHash(commit.Hash) || !commit.Parents.All(IsHash)) return "";
        // "top,literal": the path counts from the repository's root and no character in it is a pattern or an option.
        List<string> paths = [$":(top,literal){file.Path}"];
        if (file.OldPath is { } old) paths.Add($":(top,literal){old}");
        var result = await Run(git, folder, [.. Compare(commit), "-p", "--no-color", "--submodule=short", .. Trees(commit), "--", .. paths]).ConfigureAwait(false);
        var text = result.Ok ? result.Output : FirstLine(result.Error);
        return text.Length > MaxDiff ? text[..MaxDiff] + "\n…" : text.TrimEnd();
    }

    private static string[] Compare(GitCommit commit) =>
        ["diff-tree", "-r", "-M", "--root", "--no-commit-id", "--no-ext-diff", "--no-textconv"];

    private static string[] Trees(GitCommit commit) => commit.Parents.Count > 0 ? [commit.Parents[0], commit.Hash] : [commit.Hash];

    /// <summary>
    /// How many files have changes that are not committed. <c>git status</c> runs the "clean" filter of a file it has
    /// to read; a filter that only this folder's settings name is switched off for the call.
    /// </summary>
    private static async Task<int> CountUncommitted(string git, string folder)
    {
        var status = await GitRunner.Look(git, folder, "status", "--porcelain", "-z", "-uall").ConfigureAwait(false);
        return status.Ok ? CountStatus(status.Output) : 0;
    }

    /// <summary>The filter settings (from <c>git config --show-scope -z</c>) that the folder sets and the person's own settings do not.</summary>
    internal static IReadOnlyList<string> FolderOnlyFilters(string output)
    {
        var parts = output.Split('\0');
        var own = new HashSet<string>(StringComparer.Ordinal);
        var folder = new List<(string Key, string Entry)>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var entry = parts[i + 1];
            var end = entry.IndexOf('\n');
            var key = end < 0 ? entry : entry[..end];
            if (parts[i] is "local" or "worktree") folder.Add((key, entry));
            else own.Add(entry);
        }
        return folder.Where(item => !own.Contains(item.Entry)).Select(item => item.Key).Distinct().ToList();
    }

    /// <summary>Entries of <c>git status --porcelain -z</c>: a rename or copy is followed by its old path.</summary>
    internal static int CountStatus(string output)
    {
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var count = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            count++;
            if (parts[i].Length > 2 && (parts[i][0] is 'R' or 'C' || parts[i][1] is 'R' or 'C')) i++;
        }
        return count;
    }

    internal static List<GitCommit> ParseLog(string output)
    {
        var parts = output.Split('\0');
        var commits = new List<GitCommit>();
        for (var i = 0; i + 5 < parts.Length; i += 6)
        {
            var hash = parts[i].Trim('\n');
            if (!IsHash(hash)) break;
            var when = long.TryParse(parts[i + 3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, 253_402_300_799))
                : DateTimeOffset.UnixEpoch;
            commits.Add(new GitCommit(hash, parts[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries), parts[i + 2], when, parts[i + 5], ParseRefs(parts[i + 4])));
        }
        return commits;
    }

    /// <summary>The names of <c>%D</c> with full ref names. A ref name holds no space, so ", " only ever separates two.</summary>
    internal static IReadOnlyList<GitRef> ParseRefs(string decoration)
    {
        var refs = new List<GitRef>();
        foreach (var raw in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Strip(Strip(raw, "HEAD -> "), "tag: ");
            if (name.StartsWith("refs/heads/", StringComparison.Ordinal)) refs.Add(new GitRef(GitRefKind.Branch, name["refs/heads/".Length..]));
            else if (name.StartsWith("refs/tags/", StringComparison.Ordinal)) refs.Add(new GitRef(GitRefKind.Tag, name["refs/tags/".Length..]));
            else if (name.StartsWith("refs/remotes/", StringComparison.Ordinal) && !name.EndsWith("/HEAD", StringComparison.Ordinal))
                refs.Add(new GitRef(GitRefKind.Remote, name["refs/remotes/".Length..]));
        }
        return refs;
    }

    /// <summary>Joins <c>--name-status -z</c> with <c>--numstat -z</c> of the same comparison.</summary>
    internal static IReadOnlyList<GitFileChange> ParseFiles(string nameStatus, string numstat)
    {
        var counts = new Dictionary<string, (int?, int?)>(StringComparer.Ordinal);
        var parts = numstat.Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var fields = parts[i].Split('\t', 3);
            if (fields.Length < 3) continue;
            var path = fields[2];
            // A rename leaves the path empty here and puts the old and the new one after it.
            if (path.Length == 0 && i + 2 < parts.Length)
            {
                path = parts[i + 2];
                i += 2;
            }
            counts[path] = (Number(fields[0]), Number(fields[1]));
        }
        var files = new List<GitFileChange>();
        var names = nameStatus.Split('\0');
        for (var i = 0; i + 1 < names.Length; i++)
        {
            if (names[i].Length == 0) continue;
            var status = names[i][0];
            string? old = null;
            if (status is 'R' or 'C' && i + 2 < names.Length) old = names[++i];
            var path = names[++i];
            var (added, removed) = counts.GetValueOrDefault(path);
            files.Add(new GitFileChange(status, path, old, added, removed));
        }
        return files;
    }

    /// <summary>A commit's time in words, and as a date once it is a week old.</summary>
    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var age = now - when;
        if (age < TimeSpan.FromMinutes(1) && age > TimeSpan.FromMinutes(-5)) return Loc.T("githistory.just_now");
        if (age > TimeSpan.Zero && age < TimeSpan.FromHours(1)) return Loc.T("githistory.minutes_ago", ("count", (int)age.TotalMinutes));
        if (age > TimeSpan.Zero && age < TimeSpan.FromDays(1)) return Loc.T("githistory.hours_ago", ("count", (int)age.TotalHours));
        var days = (now.ToLocalTime().Date - when.ToLocalTime().Date).Days;
        if (days == 1) return Loc.T("chat.day_yesterday");
        if (days is > 1 and < 7) return Loc.T("githistory.days_ago", ("count", days));
        return when.ToLocalTime().ToString("d MMM yyyy", Loc.Culture);
    }

    private static bool IsHash(string text) => text.Length is 40 or 64 && text.All(char.IsAsciiHexDigit);

    private static int? Number(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string Strip(string text, string prefix) => text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;

    private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}
