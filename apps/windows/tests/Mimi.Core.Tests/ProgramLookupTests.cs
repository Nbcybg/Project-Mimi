using System.Diagnostics;
using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

/// <summary>
/// Windows looks in the current folder (and beside the app) before PATH for a program named without a path, so
/// a file planted there would run instead of the real one. Some terminals set
/// <c>NoDefaultCurrentDirectoryInExePath</c>, which hides this and which the app does not have: each test takes
/// it out first, and has a control showing the planted program does run for a bare name. The current folder and
/// the variable are one per process; the suite runs one test at a time (AssemblyInfo.cs).
/// </summary>
public sealed class ProgramLookupTests : IDisposable
{
    private const string Variable = "NoDefaultCurrentDirectoryInExePath";
    private readonly string? hidden = Environment.GetEnvironmentVariable(Variable);
    private readonly string before = Directory.GetCurrentDirectory();
    private readonly string planted = Directory.CreateTempSubdirectory("mimi-planted-").FullName;

    public ProgramLookupTests() => Environment.SetEnvironmentVariable(Variable, null);

    public void Dispose()
    {
        Directory.SetCurrentDirectory(before);
        Environment.SetEnvironmentVariable(Variable, hidden);
        for (var attempt = 0; Directory.Exists(planted); attempt++)
        {
            try
            {
                Directory.Delete(planted, recursive: true);
            }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>A copy of cmd.exe under another program's name.</summary>
    private string Plant(string name)
    {
        var file = Path.Combine(planted, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), file);
        return file;
    }

    [Fact]
    public void A_publisher_signature_is_read_by_the_real_PowerShell()
    {
        if (!OperatingSystem.IsWindows()) return;
        Plant("powershell.exe");
        Directory.SetCurrentDirectory(planted);
        // Control: for a bare name, the planted copy of cmd runs (it prints cmd's copyright line).
        var control = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using (var process = Process.Start(control)!)
        {
            process.StandardInput.Close();
            Assert.Contains("(c) Microsoft Corporation", process.StandardOutput.ReadToEnd());
            process.WaitForExit();
        }
        // Windows' own cmd.exe is signed; only the real PowerShell can say so.
        Assert.True(Updater.SignatureOf(Path.Combine(Environment.SystemDirectory, "cmd.exe")).Valid);
    }

    [Fact]
    public void A_program_is_found_only_in_a_PATH_folder_given_by_its_full_path()
    {
        Plant("node.exe");
        var real = Directory.CreateDirectory(Path.Combine(planted, "real")).FullName;
        File.WriteAllText(Path.Combine(real, "node.exe"), "");
        Directory.SetCurrentDirectory(planted);
        // An empty entry, "." and a relative one all mean the current folder.
        Assert.Null(Programs.OnPath("node.exe", ";.;real;"));
        Assert.Equal(Path.Combine(real, "node.exe"), Programs.OnPath("node.exe", $";.;\"{real}\""));
        Assert.Equal(Path.Combine(real, "node.exe"), Programs.Resolve("node", $".;{real}"));
        Assert.Null(Programs.Resolve("node", "."));
        // A program already named by its full path is taken as it is.
        Assert.Equal(Path.Combine(real, "node.exe"), Programs.Resolve(Path.Combine(real, "node.exe"), ""));
    }

    [Fact]
    public async Task The_local_core_never_starts_a_node_it_did_not_find_on_PATH()
    {
        if (!OperatingSystem.IsWindows()) return;
        Plant("mimi-no-such-node.exe");
        Directory.SetCurrentDirectory(planted);
        using var core = new LocalCore();
        var error = await Assert.ThrowsAnyAsync<Exception>(() => core.Start(new LocalCore.Launch("mimi-no-such-node", "x.ts", planted)));
        Assert.Contains("PATH", error.Message);
        Assert.False(core.Running);
    }

    [Fact]
    public void The_workspace_terminal_shell_is_named_by_its_full_path()
    {
        Plant("powershell.exe");
        Plant("pwsh.exe");
        Directory.SetCurrentDirectory(planted);
        var windows = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var fallback = Programs.TerminalShell(";.;");
        Assert.Equal($"\"{windows}\" -NoLogo", fallback.Command);
        Assert.False(fallback.IsPwsh);
        var chosen = Programs.TerminalShell($";{planted}");
        Assert.Equal($"\"{Path.Combine(planted, "pwsh.exe")}\" -NoLogo", chosen.Command);
        Assert.True(chosen.IsPwsh);
    }

    [Fact]
    public void The_swap_script_runs_Windows_own_tools_not_ones_in_the_current_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var marker = Path.Combine(planted, "planted-ran.txt");
        foreach (var tool in new[] { "tasklist", "find", "timeout", "robocopy" })
        {
            File.WriteAllText(Path.Combine(planted, $"{tool}.bat"), $"@echo {tool}>>\"{marker}\"\r\n@exit /b 1\r\n");
        }
        var stage = Path.Combine(planted, "stage");
        var source = Path.Combine(stage, "new", "Mimi");
        var target = Path.Combine(planted, "app");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(source, "version.txt"), "new");

        void Run(string script)
        {
            var file = Path.Combine(planted, "update.cmd");
            File.WriteAllText(file, script);
            var start = Updater.SwapProcess(file, source, target, stage);
            start.WorkingDirectory = planted;
            start.Environment.Remove(Variable);
            using var process = Process.Start(start)!;
            Assert.True(process.WaitForExit(60_000));
        }

        // Control: a script that only names the tools runs the planted ones.
        Run("@echo off\r\nrobocopy a b\r\n");
        Assert.True(File.Exists(marker));
        File.Delete(marker);

        var lines = Updater.SwapScript(999999, mirror: false).Split("\r\n").ToList();
        // The new app must not inherit the setting: it is cleared before the line that starts it.
        var start = lines.FindIndex(line => line.StartsWith("start ", StringComparison.Ordinal));
        Assert.Equal($"set \"{Variable}=\"", lines[start - 1]);
        lines.RemoveAt(start);
        Run(string.Join("\r\n", lines));
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "version.txt")));
    }
}
