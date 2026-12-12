using System.ComponentModel;
using System.Diagnostics;

namespace Mimi.App.Services;

/// <summary>
/// This process's own footprint for the graphics page (WP4): private/working RAM from
/// <see cref="Process"/>, GPU 3D utilisation and dedicated VRAM from the same GPU counters the
/// measure script reads (through <see cref="PerformanceCounter"/>, which resolves the English
/// counter names on a Thai Windows too). Null GPU numbers when the counters refuse.
/// </summary>
internal sealed class AppUsage : IDisposable
{
    public sealed record Sample(long PrivateBytes, long WorkingSetBytes, double? Gpu3DPercent, double? GpuDedicatedBytes);

    private readonly int pid = Environment.ProcessId;
    private bool disposed;

    public Sample Take()
    {
        using var process = Process.GetCurrentProcess();
        double? gpu3d = null;
        double? dedicated = null;
        if (!disposed)
        {
            try
            {
                gpu3d = Sum("GPU Engine", "Utilization Percentage", instance => instance.Contains($"pid_{pid}_", StringComparison.Ordinal) && instance.Contains("engtype_3D", StringComparison.Ordinal));
                dedicated = Sum("GPU Process Memory", "Dedicated Usage", instance => instance.Contains($"pid_{pid}_", StringComparison.Ordinal));
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
            {
                gpu3d = null;
                dedicated = null;
            }
        }
        return new Sample(process.PrivateMemorySize64, process.WorkingSet64, gpu3d, dedicated);
    }

    /// <summary>Sums one counter over this process's instances (created and disposed per sample; the page asks every 2 s).</summary>
    private static double? Sum(string category, string counter, Func<string, bool> mine)
    {
        var total = 0.0;
        var any = false;
        foreach (var instance in new PerformanceCounterCategory(category).GetInstanceNames())
        {
            if (!mine(instance)) continue;
            using var value = new PerformanceCounter(category, counter, instance);
            total += value.NextValue();
            any = true;
        }
        return any ? total : null;
    }

    public void Dispose() => disposed = true;
}
