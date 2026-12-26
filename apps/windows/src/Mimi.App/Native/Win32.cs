using System.Runtime.InteropServices;

namespace Mimi.App.Native;

/// <summary>The few Win32 calls WinUI has no API for: the tray icon, its menu, idle time and screen lock.</summary>
internal static partial class Win32
{
    public const int WM_APP = 0x8000;
    public const int WM_COMMAND = 0x0111;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_CONTEXTMENU = 0x007B;
    public const int WM_WTSSESSION_CHANGE = 0x02B1;
    public const int WTS_SESSION_LOCK = 0x7;
    public const int NIN_SELECT = 0x0400;
    public const int NIN_KEYSELECT = 0x0401;

    public const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    public const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    public const uint NOTIFYICON_VERSION_4 = 4;

    public const uint MF_STRING = 0, MF_GRAYED = 1, MF_CHECKED = 8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800, MF_RADIOCHECK = 0x200;
    public const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2, TPM_BOTTOMALIGN = 0x20, TPM_LAYOUTRTL = 0x8000;

    public const uint MB_YESNO = 4, MB_OK = 0, MB_ICONWARNING = 0x30, MB_ICONERROR = 0x10, MB_ICONQUESTION = 0x20, MB_DEFBUTTON2 = 0x100, MB_TOPMOST = 0x40000, MB_SETFOREGROUND = 0x10000, MB_RIGHT = 0x80000, MB_RTLREADING = 0x100000;
    public const int IDYES = 6;

    public const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;

    public static readonly nint HWND_MESSAGE = -3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public int cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public int cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    public delegate nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    public static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);

    [DllImport("user32.dll")]
    public static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    public static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hWnd, nint tpm);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? className, string windowName);


    private delegate int TaskDialogCallback(nint window, uint notification, nint wParam, nint lParam, nint data);

    /// <summary>TASKDIALOGCONFIG (commctrl.h packs it to one byte).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct TaskDialogConfig
    {
        public uint Size;
        public nint Parent;
        public nint Instance;
        public uint Flags;
        public uint CommonButtons;
        public string WindowTitle;
        public nint MainIcon;
        public string? MainInstruction;
        public string Content;
        public uint ButtonCount;
        public nint Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public nint RadioButtons;
        public int DefaultRadioButton;
        public string? VerificationText;
        public string? ExpandedInformation;
        public string? ExpandedControlText;
        public string? CollapsedControlText;
        public nint FooterIcon;
        public string? Footer;
        public TaskDialogCallback Callback;
        public nint CallbackData;
        public uint Width;
    }

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    private static extern int TaskDialogIndirect(ref TaskDialogConfig config, out int button, out int radioButton, [MarshalAs(UnmanagedType.Bool)] out bool verification);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool BringToTop(nint window, nint after, int x, int y, int width, int height, uint flags);

    /// <summary>
    /// A question with "No" as the default button and, when given, one tick box, unticked. The box comes to the front
    /// while the person may be typing somewhere else, so a letter alone (Windows takes "Y" for Yes) and a click in
    /// its first half second do not count as Yes. Where the task dialog cannot be shown it is the plain box, and
    /// nothing is ticked.
    /// </summary>
    public static (bool Yes, bool Ticked) AskWithTick(string title, string text, string? tick)
    {
        const uint TDF_VERIFICATION_ONLY_YES_NO = 0x0002 | 0x0004; // TDCBF_YES_BUTTON | TDCBF_NO_BUTTON
        const uint TDF_SIZE_TO_CONTENT = 0x01000000, TDF_RTL_LAYOUT = 0x0200;
        const uint TDN_CREATED = 0, TDN_BUTTON_CLICKED = 2, SWP_NOSIZE = 1, SWP_NOMOVE = 2;
        const int S_FALSE = 1; // keep the box open
        const int IDNO = 7;
        const nint HWND_TOPMOST = -1, TD_WARNING_ICON = 0xFFFF;
        var shownAt = long.MaxValue;
        TaskDialogCallback onTop = (window, notification, button, _, _) =>
        {
            if (notification == TDN_BUTTON_CLICKED) return button == IDYES && (Environment.TickCount64 - shownAt < 500 || LetterAlone()) ? S_FALSE : 0;
            if (notification != TDN_CREATED) return 0;
            shownAt = Environment.TickCount64;
            BringToTop(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE);
            SetForegroundWindow(window);
            return 0;
        };
        var config = new TaskDialogConfig
        {
            Size = (uint)Marshal.SizeOf<TaskDialogConfig>(),
            Flags = TDF_SIZE_TO_CONTENT | (Mimi.Core.Loc.IsRightToLeft ? TDF_RTL_LAYOUT : 0),
            CommonButtons = TDF_VERIFICATION_ONLY_YES_NO,
            WindowTitle = title,
            MainIcon = TD_WARNING_ICON,
            Content = text,
            DefaultButton = IDNO,
            VerificationText = tick,
            Callback = onTop,
        };
        try
        {
            var result = TaskDialogIndirect(ref config, out var button, out _, out var ticked);
            GC.KeepAlive(onTop);
            if (result == 0) return (button == IDYES, button == IDYES && ticked);
        }
        catch (EntryPointNotFoundException)
        {
            // an old comctl32: the plain box below
        }
        return (PlainAsk(title, text), false);
    }

    /// <summary>A letter key is down without Alt: typing meant for another window, not an answer.</summary>
    private static bool LetterAlone()
    {
        const int VK_MENU = 0x12;
        if (GetKeyState(VK_MENU) < 0) return false;
        for (var key = (int)'A'; key <= 'Z'; key++)
        {
            if (GetKeyState(key) < 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Answers "No" to the open message box with this title, from any thread (a question nobody answered in time
    /// must not stay on screen; PostMessage is safe to call while the box holds the UI thread).
    /// </summary>
    public static void DismissAsk(string title)
    {
        const uint WM_COMMAND = 0x0111;
        const int IDNO = 7;
        const uint TDM_CLICK_BUTTON = 0x0400 + 102;
        var box = FindWindowW(null, title);
        if (box == 0) return;
        // A task dialog (the one with the tick) listens for its own message, a message box for the command.
        PostMessageW(box, TDM_CLICK_BUTTON, IDNO, 0);
        PostMessageW(box, WM_COMMAND, IDNO, 0);
    }

    [DllImport("user32.dll")]
    public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [DllImport("wtsapi32.dll")]
    public static extern bool WTSRegisterSessionNotification(nint hWnd, uint flags);

    [DllImport("wtsapi32.dll")]
    public static extern bool WTSUnRegisterSessionNotification(nint hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string? name);

    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001, ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Prevent sleep/screen-off while the app runs; call again with false to release.</summary>
    public static void KeepAwake(bool on) => SetThreadExecutionState(on
        ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED
        : ES_CONTINUOUS);

    /// <summary>How long nobody touched the keyboard or mouse.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime)) : TimeSpan.Zero;
    }

    /// <summary>A yes/no box of the system (works with the window hidden), like Electron's dialog.showMessageBox.</summary>
    public static bool Ask(string title, string text, bool defaultNo = true) =>
        defaultNo ? AskWithTick(title, text, null).Yes : PlainAsk(title, text, defaultNo: false);

    private static bool PlainAsk(string title, string text, bool defaultNo = true) =>
        MessageBoxW(0, text, title, MB_YESNO | MB_ICONWARNING | MB_TOPMOST | MB_SETFOREGROUND | Reading | (defaultNo ? MB_DEFBUTTON2 : 0)) == IDYES;

    public static void Tell(string title, string text, bool error = false) =>
        MessageBoxW(0, text, title, MB_OK | (error ? MB_ICONERROR : MB_ICONWARNING) | MB_TOPMOST | MB_SETFOREGROUND | Reading);

    private static uint Reading => Mimi.Core.Loc.IsRightToLeft ? MB_RIGHT | MB_RTLREADING : 0;
}
