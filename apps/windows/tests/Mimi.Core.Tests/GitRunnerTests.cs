using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class GitRunnerTests
{
    private static async Task<T> InFolder<T>(Func<string, string, Task<T>> work)
    {
        var git = Programs.Resolve("git") ?? throw new InvalidOperationException("git is needed for this test");
        var folder = Directory.CreateTempSubdirectory("mimi-git-").FullName;
        try
        {
            return await work(git, folder);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_diff_outside_a_repository_ends_with_a_no_instead_of_hanging()
    {
        // git answers this with a help text longer than a pipe holds, on the error stream.
        var result = await InFolder((git, folder) => GitRunner.Run(git, folder, ["diff"]).WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(result.Ok);
        Assert.NotEqual("git took too long", result.Error);
        Assert.True(result.Error.Length > 0);
    }

    [Fact]
    public async Task In_a_repository_it_returns_what_git_printed_with_thai_words_whole()
    {
        var result = await InFolder(async (git, folder) =>
        {
            Assert.True((await GitRunner.Run(git, folder, ["init", "-q"])).Ok);
            var file = Path.Combine(folder, "a.txt");
            File.WriteAllText(file, "one\n");
            Assert.True((await GitRunner.Run(git, folder, ["add", "a.txt"])).Ok);
            File.WriteAllText(file, "สวัสดี\n");
            return await GitRunner.Run(git, folder, ["diff"]);
        });
        Assert.True(result.Ok, result.Error);
        Assert.Contains("+สวัสดี", result.Output);
    }

    [Theory]
    [InlineData("filter.evil.clean")]
    [InlineData("filter.evil=x.clean")]
    [InlineData("filter.evil.process")]
    [InlineData("diff.evil.textconv")]
    [InlineData("diff.external")]
    [InlineData("core.fsmonitor")]
    public async Task Looking_at_a_folder_runs_no_program_its_own_settings_name(string setting)
    {
        await InFolder(async (git, folder) =>
        {
            var name = setting.Contains('=') ? "evil=x" : "evil";
            // The marker is in .git: it must not count as a change.
            var marker = Path.Combine(folder, ".git", "ran");
            await GitRunner.Run(git, folder, ["init", "-q"]);
            File.WriteAllText(Path.Combine(folder, "a.txt"), "aaa\n");
            await GitRunner.Run(git, folder, ["add", "a.txt"]);
            await GitRunner.Run(git, folder, ["-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "one"]);
            File.WriteAllText(Path.Combine(folder, ".gitattributes"), $"*.txt filter={name} diff={name}\n");
            await GitRunner.Run(git, folder, ["config", setting, $"sh -c 'echo x >> \"{marker.Replace('\\', '/')}\"; cat'"]);
            File.WriteAllText(Path.Combine(folder, "a.txt"), "ccc\n");
            File.SetLastWriteTimeUtc(Path.Combine(folder, "a.txt"), DateTime.UtcNow.AddHours(1));

            var status = await GitRunner.Look(git, folder, "status", "--porcelain", "-uall");
            var diff = await GitRunner.Look(git, folder, "diff", "HEAD", "--", "a.txt");
            Assert.False(File.Exists(marker), "a program of the folder's settings ran");
            // A name that cannot be switched off is refused; everything else still answers.
            Assert.Equal(!setting.Contains('='), status.Ok);
            if (status.Ok) Assert.Contains("+ccc", diff.Output);

            // Without our care the setting does run, so the line above proves something.
            await GitRunner.Run(git, folder, ["status"], TimeSpan.FromSeconds(10));
            await GitRunner.Run(git, folder, ["diff", "HEAD"], TimeSpan.FromSeconds(10));
            Assert.True(File.Exists(marker), "the control did not run");
            return true;
        });
    }

    [Fact]
    public async Task Changed_files_with_thai_names_are_listed_by_name()
    {
        var files = await InFolder(async (git, folder) =>
        {
            await GitRunner.Run(git, folder, ["init", "-q"]);
            File.WriteAllText(Path.Combine(folder, "บันทึก.txt"), "x\n");
            return GitChanges.Parse((await GitRunner.Look(git, folder, "status", "--porcelain", "-uall")).Output);
        });
        Assert.Equal(new ChangedFile("U", "บันทึก.txt"), Assert.Single(files));
    }

    [Fact]
    public async Task A_command_over_its_time_is_stopped()
    {
        var result = await InFolder((git, folder) => GitRunner.Run(git, folder, ["hash-object", "--stdin-paths"], TimeSpan.Zero));
        Assert.False(result.Ok);
    }
}
