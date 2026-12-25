using System.Runtime.InteropServices;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// Enumerates user-facing desktop app windows on Windows via <c>EnumWindows</c>, <c>IsWindowVisible</c>,
/// <c>IsIconic</c> and <c>DwmGetWindowAttribute(DWMWA_CLOAKED)</c>, filtering out hidden, cloaked, minimized,
/// tool and tiny helper windows. Also resolves the live rectangle of a window on the screen, the same one for its picture and for input.
/// </summary>
public static partial class WindowEnumerator
{
    private const int DWMWA_CLOAKED = 14;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const int MinWindowSide = 64;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public static IReadOnlyList<CaptureSource> ListWindows()
    {
        var results = new List<CaptureSource>();
        var currentPid = (uint)Environment.ProcessId;
        var shellHwnd = GetShellWindow();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || hwnd == shellHwnd) return true;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            // Filter UWP/virtual-desktop cloaked windows.
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                return true;

            var titleLen = GetWindowTextLengthW(hwnd);
            if (titleLen <= 0) return true;

            if (!TryGetWindowFrame(hwnd.ToInt64(), out var area)) return true;
            if (area.Width < MinWindowSide || area.Height < MinWindowSide) return true;

            var buf = new char[Math.Min(titleLen + 1, 512)];
            var copied = GetWindowTextW(hwnd, buf, buf.Length);
            if (copied <= 0) return true;
            var title = new string(buf, 0, copied).Trim();
            if (title.Length == 0) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            // Skip Ferry's own overlay/banner windows while still allowing normal apps.
            if (pid == currentPid && (title.Contains("Ferry", StringComparison.OrdinalIgnoreCase) && title.Contains("screen", StringComparison.OrdinalIgnoreCase)))
                return true;

            var appName = ReadProcessName(pid);
            var h = hwnd.ToInt64();
            results.Add(new CaptureSource(
                Id: $"window:{h}",
                Kind: CaptureSourceKind.Window,
                Title: title,
                AppName: appName,
                Width: area.Width,
                Height: area.Height,
                MonitorIndex: -1,
                WindowHandle: h,
                Primary: false,
                X: area.X,
                Y: area.Y));
            return results.Count < ScreenProtocol.MaxWindows;
        }, 0);

        return results
            .OrderBy(w => w.AppName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The window as the user sees it, title bar and menu bar included and without its invisible resize border:
    /// exactly what Windows.Graphics.Capture delivers, so the picture and the clicks share one rectangle.</summary>
    public static bool TryGetWindowFrame(long hwndValue, out OutputRect frame)
    {
        frame = default;
        var hwnd = new nint(hwndValue);
        if (hwnd == 0 || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out r))
            return false;
        if (r.Right <= r.Left || r.Bottom <= r.Top) return false;
        frame = new OutputRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return true;
    }

    /// <summary>Returns false once the target HWND has been destroyed.</summary>
    public static bool IsWindowAlive(long hwndValue) => hwndValue > 0 && IsWindow(new nint(hwndValue));

    /// <summary>Returns true while the target HWND is minimized to the taskbar.</summary>
    public static bool IsWindowMinimized(long hwndValue) => hwndValue > 0 && IsIconic(new nint(hwndValue));

    private static string ReadProcessName(uint pid)
    {
        if (pid == 0) return "";
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0) return "";
        try
        {
            var buf = new char[512];
            var len = (uint)buf.Length;
            if (!QueryFullProcessImageNameW(handle, 0, buf, ref len) || len == 0) return "";
            var full = new string(buf, 0, (int)len);
            return Path.GetFileNameWithoutExtension(full);
        }
        catch (Exception)
        {
            return "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);
}
