using System.Runtime.InteropServices;

namespace Ferry.Screen.Windows.Input;

/// <summary>While one app window is shared: would input reach that app, or another one?</summary>
public interface IWindowGate
{
    /// <summary>The window seen at this desktop pixel is the shared one (or a dialog or menu of it).</summary>
    bool IsAt(long window, int x, int y);
    /// <summary>The mouse is over the shared window (the wheel goes to what is under it).</summary>
    bool IsUnderMouse(long window);
    /// <summary>Keys go to the shared window (or a dialog of it).</summary>
    bool HasFocus(long window);
    /// <summary>Asks Windows to put it in front.</summary>
    void BringToFront(long window);
}

internal sealed partial class WindowGate : IWindowGate
{
    private const uint GA_ROOT = 2, GA_ROOTOWNER = 3;

    public bool IsAt(long window, int x, int y) => Belongs(WindowFromPoint(new POINT { X = x, Y = y }), window);
    public bool IsUnderMouse(long window) => GetCursorPos(out var p) && IsAt(window, p.X, p.Y);
    public bool HasFocus(long window) => Belongs(GetForegroundWindow(), window);

    public void BringToFront(long window)
    {
        // Windows lets only the process of the latest input change the front window: an empty mouse event makes that us.
        Native.SendInput(1, [new Native.INPUT { type = Native.INPUT_MOUSE }], Marshal.SizeOf<Native.INPUT>());
        SetForegroundWindow(GetAncestor(new nint(window), GA_ROOT));
    }

    internal static nint Root(nint window) => GetAncestor(window, GA_ROOT);

    /// <summary>Both hang from the same main window.</summary>
    internal static bool SameOwner(nint a, nint b)
    {
        var root = GetAncestor(a, GA_ROOTOWNER);
        return root != 0 && root == GetAncestor(b, GA_ROOTOWNER);
    }

    internal static bool Belongs(nint seen, long window)
    {
        if (seen == 0) return false;
        var target = new nint(window);
        if (SameOwner(seen, target)) return true;
        // Menus and drop-down lists are windows of their own, without an owner to follow.
        var thread = GetWindowThreadProcessId(seen, 0);
        if (thread == 0 || thread != GetWindowThreadProcessId(target, 0)) return false;
        return ClassOf(GetAncestor(seen, GA_ROOT)) is "#32768" or "ComboLBox";
    }

    internal static string ClassOf(nint window)
    {
        var name = new char[32];
        return new string(name, 0, Math.Max(0, GetClassName(window, name, name.Length)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(POINT point);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint hWnd, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hWnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hWnd, nint processId);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(nint hWnd, [Out] char[] name, int max);
}
