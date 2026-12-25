using System.Runtime.InteropServices;
using Ferry.Screen.Windows.Input;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// The menus, drop-down lists and dialogs of one shared window. To Windows they are windows of their own, so a capture
/// of the shared window does not hold them. Never another app's windows, nor another main window of the same app.
/// </summary>
internal static class WindowPopups
{
    private const int MaxPopups = 16;

    /// <summary>A plain menu draws itself in half the time when asked the simple way.</summary>
    public static bool IsMenu(nint hwnd) => WindowGate.ClassOf(hwnd) == "#32768";

    /// <summary>What lies above the shared window and belongs to it, lowest first.</summary>
    public static List<nint> Of(long window)
    {
        var target = WindowGate.Root(new nint(window));
        var found = new List<nint>();
        var thread = GetWindowThreadProcessId(target, 0);
        if (thread == 0) return found;
        EnumWindows((hwnd, _) => // front to back
        {
            if (hwnd == target) return false; // everything further is below it
            if (GetWindowThreadProcessId(hwnd, 0) == thread && IsWindowVisible(hwnd)
                && WindowGate.Belongs(hwnd, window) && (WindowGate.SameOwner(hwnd, target) || OpenedBy(thread, target)))
                found.Add(hwnd);
            return found.Count < MaxPopups;
        }, 0);
        found.Reverse();
        return found;
    }

    /// <summary>A menu names no owner: ask which window of the thread has it open.</summary>
    private static bool OpenedBy(uint thread, nint target)
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(thread, ref info)) return false;
        var by = info.hwndMenuOwner != 0 ? info.hwndMenuOwner : info.hwndActive;
        return by != 0 && WindowGate.SameOwner(by, target);
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize, flags;
        public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public WindowEnumerator.RECT rcCaret;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, nint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
}
