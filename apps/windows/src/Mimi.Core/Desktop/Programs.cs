namespace Mimi.Core.Desktop;

/// <summary>
/// Programs by their full path. For a bare name Windows looks beside the app and in the current folder before
/// PATH, so a file left there would run instead of the real program.
/// </summary>
public static class Programs
{
    /// <summary>A program of Windows itself, under System32.</summary>
    public static string System32(params string[] parts) => Path.Combine([Environment.SystemDirectory, .. parts]);

    /// <summary><paramref name="file"/> in the first PATH folder named by its full path that has it; null when none does.</summary>
    public static string? OnPath(string file, string? path = null) =>
        (path ?? Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';')
            .Select(folder => folder.Trim().Trim('"'))
            // An empty or relative entry means "the current folder".
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, file))
            .FirstOrDefault(File.Exists);

    /// <summary>What to start for <paramref name="program"/>: itself when it is a full path, else the one on PATH, or null.</summary>
    public static string? Resolve(string program, string? path = null) =>
        Path.IsPathFullyQualified(program) ? program : OnPath(program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program : $"{program}.exe", path);

    /// <summary>The workspace terminal: PowerShell 7 when it is on PATH, else Windows PowerShell; the command line to start.</summary>
    public static (string Command, bool IsPwsh) TerminalShell(string? path = null)
    {
        var pwsh = OnPath("pwsh.exe", path);
        return ($"\"{pwsh ?? System32("WindowsPowerShell", "v1.0", "powershell.exe")}\" -NoLogo", pwsh is not null);
    }
}
