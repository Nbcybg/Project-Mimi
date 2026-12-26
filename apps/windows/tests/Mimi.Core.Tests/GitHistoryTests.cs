using System.Diagnostics;
using System.Text;
using Mimi.Core.Desktop;
using Xunit.Abstractions;

namespace Mimi.Core.Tests;

/// <summary>The Git history tab's reading, on throwaway repositories under the temp folder.</summary>
public sealed class GitHistoryTests(ITestOutputHelper log) : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("mimi-history-").FullName;
    private static readonly string Git = Programs.Resolve("git") ?? throw new InvalidOperationException("git is needed for this test");

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(temp, true);
    }

    private static async Task<string> Run(string folder, params string[] args)
    {
        var result = await GitRunner.Run(Git, folder, args);
        Assert.True(result.Ok, $"git {string.Join(' ', args)}: {result.Error}");
        return result.Output.Trim();
    }

    private async Task<string> Repository(string name = "r")
    {
        var folder = Path.Combine(temp, name);
        Directory.CreateDirectory(folder);
        await Run(folder, "init", "-q", "-b", "main");
        // Whatever this computer's own settings say.
        foreach (var (key, value) in new[] { ("user.name", "ผู้ทดสอบ"), ("user.email", "t@t"), ("commit.gpgsign", "false"), ("tag.gpgsign", "false"), ("core.autocrlf", "false") })
            await Run(folder, "config", key, value);
        return folder;
    }

    private static async Task<string> Commit(string folder, string message, params (string Name, string Text)[] files)
    {
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        await Run(folder, "add", "-A");
        await Run(folder, "commit", "-q", "--allow-empty", "-m", message);
        return await Run(folder, "rev-parse", "HEAD");
    }

    private static Task<GitHistoryPage> Load(string folder, bool all = true, int count = GitHistory.PageSize) => GitHistory.Load(Git, folder, all, count);

    [Fact]
    public async Task It_says_why_there_is_no_history()
    {
        Assert.Equal(GitHistoryState.NoGit, (await GitHistory.Load(null, temp, true)).State);
        Assert.Equal(GitHistoryState.NotRepository, (await Load(temp)).State);
        var empty = await Repository();
        Assert.Equal(GitHistoryState.NoCommits, (await Load(empty)).State);
        Assert.Equal(GitHistoryState.NoCommits, (await Load(empty, all: false)).State);
        File.WriteAllText(Path.Combine(empty, "new.txt"), "x");
        Assert.Equal(1, (await Load(empty)).Uncommitted);
    }

    [Fact]
    public async Task Merges_thai_names_tags_remote_branches_and_both_scopes()
    {
        var folder = await Repository();
        var root = await Commit(folder, "เริ่ม", ("a.txt", "one\n"));
        await Run(folder, "switch", "-q", "-c", "งาน/ลอง,สูตร");
        var side = await Commit(folder, "สูตรใหม่", ("สูตร.txt", "แกง\n"));
        await Run(folder, "switch", "-q", "main");
        var main = await Commit(folder, "แก้บน main", ("a.txt", "one\ntwo\n"));
        await Run(folder, "merge", "-q", "--no-ff", "-m", "รวม", "งาน/ลอง,สูตร");
        var merge = await Run(folder, "rev-parse", "HEAD");
        await Run(folder, "tag", "v1");
        await Run(folder, "tag", "-a", "-m", "note", "v1-annotated");
        await Run(folder, "update-ref", "refs/remotes/origin/main", root);
        await Run(folder, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        await Run(folder, "switch", "-q", "-c", "other", root);
        var other = await Commit(folder, "อีกทาง", ("b.txt", "b\n"));
        await Run(folder, "switch", "-q", "main");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "stashed\n");
        await Run(folder, "stash", "push", "-q");

        var page = await Load(folder);
        Assert.Equal((GitHistoryState.Ok, "main", merge, false, 0), (page.State, page.Branch, page.Head, page.HasMore, page.Uncommitted));
        // The stash is not part of the history; every child is above its parents.
        Assert.Equal(new[] { root, side, main, merge, other }.Order(), page.Commits.Select(commit => commit.Hash).Order());
        var places = page.Commits.Select((commit, i) => (commit.Hash, i)).ToDictionary(item => item.Hash, item => item.i);
        Assert.All(page.Commits, commit => Assert.All(commit.Parents, parent => Assert.True(places[parent] > places[commit.Hash])));
        var top = page.Commits[places[merge]];
        Assert.Equal([main, side], top.Parents);
        Assert.Equal(("รวม", "ผู้ทดสอบ"), (top.Subject, top.Author));
        Assert.Equal(new[] { "Branch:main", "Tag:v1", "Tag:v1-annotated" }, top.Refs.Select(name => $"{name.Kind}:{name.Name}").Order());
        Assert.Equal("งาน/ลอง,สูตร", Assert.Single(page.Commits[places[side]].Refs).Name);
        Assert.Equal(new GitRef(GitRefKind.Remote, "origin/main"), Assert.Single(page.Commits[places[root]].Refs));

        var current = await Load(folder, all: false);
        Assert.DoesNotContain(current.Commits, commit => commit.Hash == other);
        Assert.Equal(4, current.Commits.Count);

        var few = await Load(folder, count: 2);
        Assert.Equal((2, true), (few.Commits.Count, few.HasMore));

        await Run(folder, "switch", "-q", "--detach", side);
        var detached = await Load(folder);
        Assert.Equal(("", side), (detached.Branch, detached.Head));

        // A merge's files are what it brought into the first parent.
        var detail = await GitHistory.Detail(Git, folder, top);
        Assert.True(detail.Ok, detail.Error);
        Assert.Equal("รวม", detail.Message);
        var file = Assert.Single(detail.Files);
        Assert.Equal(('A', "สูตร.txt", (int?)1, (int?)0), (file.Status, file.Path, file.Added, file.Removed));
        Assert.Contains("+แกง", await GitHistory.Diff(Git, folder, top, file));
    }

    [Fact]
    public async Task Several_roots_and_a_merge_of_three_branches()
    {
        var folder = await Repository();
        await Commit(folder, "base", ("a.txt", "a\n"));
        foreach (var branch in new[] { "x", "y" })
        {
            await Run(folder, "switch", "-q", "-c", branch, "main");
            await Commit(folder, branch, ($"{branch}.txt", branch));
        }
        await Run(folder, "switch", "-q", "main");
        await Run(folder, "merge", "-q", "--no-ff", "-m", "octopus", "x", "y");
        await Run(folder, "switch", "-q", "--orphan", "alone");
        await Commit(folder, "second root", ("z.txt", "z"));

        var page = await Load(folder);
        Assert.Equal(2, page.Commits.Count(commit => commit.Parents.Count == 0));
        Assert.Equal(3, page.Commits.Single(commit => commit.Subject == "octopus").Parents.Count);
        Assert.Equal(page.Commits.Count, GitGraph.Layout(page.Commits).Count);
    }

    [Fact]
    public async Task A_commits_files_message_and_diffs_from_a_folder_inside_the_repository()
    {
        var folder = await Repository();
        await Commit(folder, "first", ("old name.txt", "1\n2\n3\n4\n"), ("gone.txt", "g\n"), ("sub/keep.txt", "k\n"));
        File.Move(Path.Combine(folder, "old name.txt"), Path.Combine(folder, "[ใหม่] ชื่อ.txt"));
        File.Delete(Path.Combine(folder, "gone.txt"));
        File.WriteAllBytes(Path.Combine(folder, "data.bin"), [0, 1, 2, 0, 255]);
        await Commit(folder, "หัวข้อ\n\nรายละเอียดบรรทัดแรก\nบรรทัดสอง", ("-dash.txt", "d\n"), ("[ใหม่] ชื่อ.txt", "1\n2\n3\n4\n5\n"));
        var inside = Path.Combine(folder, "sub");

        var page = await Load(inside);
        var detail = await GitHistory.Detail(Git, inside, page.Commits[0]);
        Assert.True(detail.Ok, detail.Error);
        Assert.Equal("หัวข้อ\n\nรายละเอียดบรรทัดแรก\nบรรทัดสอง", detail.Message);
        var files = detail.Files.ToDictionary(file => file.Path);
        Assert.Equal(['A', 'D', 'R', 'A'], new[] { "-dash.txt", "gone.txt", "[ใหม่] ชื่อ.txt", "data.bin" }.Select(name => files[name].Status));
        Assert.Equal(("old name.txt", (int?)1, (int?)0), (files["[ใหม่] ชื่อ.txt"].OldPath, files["[ใหม่] ชื่อ.txt"].Added, files["[ใหม่] ชื่อ.txt"].Removed));
        Assert.Null(files["data.bin"].Added);
        Assert.Contains("+d", await GitHistory.Diff(Git, inside, page.Commits[0], files["-dash.txt"]));
        var renamed = await GitHistory.Diff(Git, inside, page.Commits[0], files["[ใหม่] ชื่อ.txt"]);
        Assert.Contains("rename from old name.txt", renamed);
        Assert.Contains("+5", renamed);

        // The first commit has no parent: everything in it is new.
        var first = await GitHistory.Detail(Git, inside, page.Commits[1]);
        Assert.Equal(3, first.Files.Count);
        Assert.All(first.Files, file => Assert.Equal('A', file.Status));
    }

    [Fact]
    public async Task Uncommitted_files_shallow_clones_and_worktrees()
    {
        var folder = await Repository();
        await Commit(folder, "one", ("a.txt", "a\n"), ("b.txt", "b\nb\nb\n"));
        await Commit(folder, "two", ("a.txt", "a2\n"));
        File.WriteAllText(Path.Combine(folder, "a.txt"), "changed\n");
        File.WriteAllText(Path.Combine(folder, "untracked.txt"), "u\n");
        await Run(folder, "mv", "b.txt", "c.txt");
        Assert.Equal(3, (await Load(folder)).Uncommitted);

        await Run(temp, "clone", "-q", "--depth", "1", new Uri(folder).AbsoluteUri, "shallow");
        var shallow = await Load(Path.Combine(temp, "shallow"));
        Assert.Equal((GitHistoryState.Ok, true, 1), (shallow.State, shallow.Shallow, shallow.Commits.Count));

        var tree = Path.Combine(temp, "tree");
        await Run(folder, "worktree", "add", "-q", "-b", "สาขา", tree, "HEAD~1");
        var linked = await Load(tree);
        Assert.Equal(("สาขา", 0), (linked.Branch, linked.Uncommitted));
        Assert.Equal("one", linked.Commits.Single(commit => commit.Hash == linked.Head).Subject);
    }

    [Fact]
    public async Task No_program_named_by_the_folders_own_settings_is_run()
    {
        var folder = await Repository();
        await Commit(folder, "one", ("a.txt", "aaa\n"), (".gitattributes", "*.txt filter=evil diff=evil\n"));
        await Commit(folder, "two", ("a.txt", "bbb\n"));
        var marker = Path.Combine(temp, "ran").Replace('\\', '/');
        var program = $"sh -c 'echo x >> \"{marker}\"; cat'";
        foreach (var key in new[] { "filter.evil.clean", "filter.evil.smudge", "filter.evil.process", "diff.evil.textconv", "diff.external", "core.fsmonitor", "core.pager" })
            await Run(folder, "config", key, program);
        await Run(folder, "config", "log.showSignature", "true");
        await Run(folder, "config", "gpg.program", program);
        // Same size, another time and content: git has to read the file, which runs a clean filter.
        File.WriteAllText(Path.Combine(folder, "a.txt"), "ccc\n");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "a.txt"), DateTime.UtcNow.AddHours(1));

        var page = await Load(folder);
        Assert.Equal((GitHistoryState.Ok, 1), (page.State, page.Uncommitted));
        var detail = await GitHistory.Detail(Git, folder, page.Commits[0]);
        Assert.Contains("+bbb", await GitHistory.Diff(Git, folder, page.Commits[0], Assert.Single(detail.Files)));
        Assert.False(File.Exists(marker), "a program of the folder's settings ran");

        // The settings do run for a git without our care, so the line above proves something.
        await GitRunner.Run(Git, folder, ["status"], TimeSpan.FromSeconds(10));
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public async Task Thousands_of_commits_load_without_a_long_wait()
    {
        var folder = await Repository();
        var stream = new StringBuilder();
        void Data(string text) => stream.Append("data ").Append(Encoding.UTF8.GetByteCount(text)).Append('\n').Append(text).Append('\n');
        int main = 0, side = 0;
        for (var i = 1; i <= 5000; i++)
        {
            var aside = i % 9 == 4;
            var merge = i % 9 == 7 ? side : 0;
            stream.Append("commit refs/heads/").Append(aside ? $"งาน/{i % 5}" : "main").Append('\n').Append("mark :").Append(i).Append('\n')
                .Append("committer T <t@t> ").Append(1_700_000_000 + i * 600).Append(" +0700\n");
            Data($"commit ที่ {i}");
            if (main > 0) stream.Append("from :").Append(main).Append('\n');
            if (merge > 0) stream.Append("merge :").Append(merge).Append('\n');
            stream.Append($"M 100644 inline f{i % 40}.txt\n");
            Data($"line {i}");
            if (aside) side = i;
            else main = i;
            if (merge > 0) side = 0;
        }
        var start = new ProcessStartInfo(Git) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        start.ArgumentList.Add("fast-import");
        start.ArgumentList.Add("--quiet");
        using (var import = Process.Start(start)!)
        {
            var bytes = Encoding.UTF8.GetBytes(stream.ToString());
            await import.StandardInput.BaseStream.WriteAsync(bytes);
            import.StandardInput.Close();
            await import.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));
            Assert.Equal(0, import.ExitCode);
        }
        await Run(folder, "reset", "-q", "--hard", "main");

        var clock = Stopwatch.StartNew();
        var first = await Load(folder);
        var firstTime = clock.Elapsed;
        clock.Restart();
        var all = await Load(folder, count: 5000);
        var allTime = clock.Elapsed;
        clock.Restart();
        var rows = GitGraph.Layout(all.Commits);
        var layoutTime = clock.Elapsed;
        log.WriteLine($"200: {firstTime.TotalMilliseconds:0} ms; 5000: {allTime.TotalMilliseconds:0} ms; layout: {layoutTime.TotalMilliseconds:0} ms; widest {rows.Max(row => row.Width)}");

        Assert.Equal((200, true, 5000), (first.Commits.Count, first.HasMore, rows.Count));
        Assert.True(firstTime < TimeSpan.FromSeconds(10) && allTime < TimeSpan.FromSeconds(10) && layoutTime < TimeSpan.FromSeconds(2));
    }
}
