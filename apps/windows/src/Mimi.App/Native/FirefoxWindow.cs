using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Mimi.App.Native;

/// <summary>A picture of a window: 32-bit BGRA rows, top to bottom, alpha already opaque.</summary>
internal sealed record WindowPicture(byte[] Bgra, int Width, int Height);

/// <summary>
/// The Firefox window that Mimi opened with its own profile: finding it and taking a picture of it. Firefox cannot be
/// embedded in WinUI and the process that is started hands over to another one at once (the handle Mimi gets is
/// finished in a moment), so the window is found by the profile in the command line of the running process.
/// </summary>
internal static class FirefoxWindow
{
    private const int ProcessQueryInformation = 0x0400;
    private const int ProcessVmRead = 0x0010;
    private const int PwRenderFullContent = 2;
    private const int SwRestore = 9;
    private const int GwOwner = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint Reserved1;
        public nint PebBaseAddress;
        public nint Reserved2a;
        public nint Reserved2b;
        public nint UniqueProcessId;
        public nint Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(nint process, int information, ref ProcessBasicInformation buffer, int size, out int returned);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint device, int flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint device);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint device);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint device, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint device, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint device);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint device, nint bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);

    /// <summary>The main window of the Firefox that runs with this profile, or 0 when there is none.</summary>
    public static nint Find(string profileDir)
    {
        foreach (var process in Process.GetProcessesByName("firefox"))
        {
            using (process)
            {
                var line = CommandLine(process.Id);
                if (line is null || line.Contains("-contentproc", StringComparison.Ordinal)) continue;
                if (!line.Contains(profileDir, StringComparison.OrdinalIgnoreCase)) continue;
                var window = MainWindow(process.Id);
                if (window != 0) return window;
            }
        }
        return 0;
    }

    public static bool IsMinimized(nint window) => IsIconic(window);

    /// <summary>Brings the window to the front (restoring it when it is minimized).</summary>
    public static void Raise(nint window)
    {
        if (IsIconic(window)) ShowWindow(window, SwRestore);
        SetForegroundWindow(window);
    }

    /// <summary>The window as it looks now, or null when it cannot be drawn (minimized, no size, or the system refused).</summary>
    public static WindowPicture? Capture(nint window)
    {
        if (IsIconic(window) || !GetWindowRect(window, out var rect)) return null;
        var (width, height) = (rect.Right - rect.Left, rect.Bottom - rect.Top);
        if (width <= 0 || height <= 0) return null;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(window, memory, PwRenderFullContent)) return null;
            var info = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var bits = new byte[width * height * 4];
            if (GetDIBits(memory, bitmap, 0, (uint)height, bits, ref info, 0) == 0) return null;
            // GDI leaves the alpha at 0, which an encoder would read as transparent.
            for (var at = 3; at < bits.Length; at += 4) bits[at] = 255;
            return new WindowPicture(bits, width, height);
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private static nint MainWindow(int pid)
    {
        nint found = 0;
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != pid || !IsWindowVisible(window) || GetWindow(window, GwOwner) != 0) return true;
            name.Clear();
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "MozillaWindowClass") return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    /// <summary>The command line of a process of this user (read from its PEB), or null when it cannot be read.</summary>
    private static string? CommandLine(int pid)
    {
        var process = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, pid);
        if (process == 0) return null;
        try
        {
            var basic = new ProcessBasicInformation();
            if (NtQueryInformationProcess(process, 0, ref basic, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0 || basic.PebBaseAddress == 0) return null;
            // x64 layouts: PEB.ProcessParameters at 0x20; RTL_USER_PROCESS_PARAMETERS.CommandLine (a UNICODE_STRING) at 0x70.
            var pointer = new byte[8];
            if (!ReadProcessMemory(process, basic.PebBaseAddress + 0x20, pointer, 8, out _)) return null;
            var parameters = (nint)BitConverter.ToInt64(pointer);
            var text = new byte[16];
            if (parameters == 0 || !ReadProcessMemory(process, parameters + 0x70, text, 16, out _)) return null;
            int length = BitConverter.ToUInt16(text, 0);
            var buffer = (nint)BitConverter.ToInt64(text, 8);
            if (length == 0 || buffer == 0) return null;
            var chars = new byte[length];
            return ReadProcessMemory(process, buffer, chars, length, out _) ? Encoding.Unicode.GetString(chars) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
