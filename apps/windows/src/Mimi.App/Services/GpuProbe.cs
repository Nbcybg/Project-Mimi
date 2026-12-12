using Microsoft.Win32;

namespace Mimi.App.Services;

/// <summary>
/// The primary display adapter (name + dedicated video memory), read from the display class keys —
/// no WMI, so it works the same on every Windows language. Used once, on a fresh install, to pick
/// the graphics preset this computer starts with (WP4): integrated graphics Low, a 4 GB card
/// (the dev machine's GTX 1050 Ti) Medium, 8 GB and up High.
/// </summary>
internal static class GpuProbe
{
    public sealed record Adapter(string Name, ulong VramBytes);

    private const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    private static ulong? MemoryOf(object? value) => value switch
    {
        ulong number => number,
        long number when number > 0 => (ulong)number,
        int number => (ulong)(uint)number,
        _ => null,
    };

    /// <summary>The adapter with the most video memory (the discrete card when there are two), or none.</summary>
    public static Adapter? Primary()
    {
        Adapter? best = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(DisplayClass);
            if (key is null) return null;
            foreach (var subName in key.GetSubKeyNames())
            {
                if (subName.Length == 0 || !char.IsDigit(subName[0])) continue;
                RegistryKey? sub;
                try { sub = key.OpenSubKey(subName); }
                catch (System.Security.SecurityException) { continue; }
                if (sub is null) continue;
                using var adapter = sub;
                var name = sub.GetValue("DriverDesc") as string ?? sub.GetValue("DeviceDesc") as string ?? "";
                // The 64-bit value first: HardwareInformation.MemorySize is a signed 32-bit count
                // and a 4 GB card reads back negative (4293918720 as int), which would look like no VRAM.
                var bytes = MemoryOf(sub.GetValue("HardwareInformation.qwMemorySize")) is { } wide
                    ? wide
                    : MemoryOf(sub.GetValue("HardwareInformation.MemorySize")) ?? 0UL;
                if (name.Length == 0) continue;
                if (best is null || bytes > best.VramBytes) best = new Adapter(name, bytes);
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            // no adapter readable: the caller falls back to the balanced preset
        }
        return best;
    }
}
