using System.Runtime.InteropServices;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Windows.Capture;

namespace Ferry.Screen.Windows.Input;

/// <summary>Coordinate maths for SendInput (pure).</summary>
public static class PointerMath
{
    /// <summary>
    /// 0..65535 across <paramref name="area"/> (the shared monitor, or all monitors) → SendInput's 0..65535 across the
    /// whole virtual desktop (used with MOUSEEVENTF_VIRTUALDESK; plain ABSOLUTE would map onto the primary monitor only).
    /// </summary>
    public static (int X, int Y) ToAbsolute(int x, int y, OutputRect area, OutputRect virtualScreen)
    {
        static int Axis(int n, int start, int length, int vStart, int vLength)
        {
            var pixel = start + Math.Round(n * (length - 1) / (double)ScreenProtocol.MaxCoordinate);
            if (vLength <= 1) return 0;
            return (int)Math.Clamp(Math.Round((pixel - vStart) * ScreenProtocol.MaxCoordinate / (double)(vLength - 1)), 0, ScreenProtocol.MaxCoordinate);
        }
        return (Axis(x, area.X, area.Width, virtualScreen.X, virtualScreen.Width),
                Axis(y, area.Y, area.Height, virtualScreen.Y, virtualScreen.Height));
    }

    /// <summary>Maps normalized 0..65535 pointer coordinates over a captured window's client rectangle
    /// (already converted to virtual-desktop screen pixels via <c>GetClientRect</c> + <c>ClientToScreen</c>)
    /// into SendInput's 0..65535 virtual-desktop space.</summary>
    public static (int X, int Y) WindowClientToVirtualDesktop(int x, int y, OutputRect clientRectOnScreen, OutputRect virtualScreen) =>
        ToAbsolute(x, y, clientRectOnScreen, virtualScreen);

    /// <summary>The rectangle around all monitors (what an "all monitors" picture shows).</summary>
    public static OutputRect Bounds(IReadOnlyList<OutputRect> monitors)
    {
        var left = monitors.Min(m => m.X);
        var top = monitors.Min(m => m.Y);
        return new OutputRect(left, top, monitors.Max(m => m.X + m.Width) - left, monitors.Max(m => m.Y + m.Height) - top);
    }
}

/// <summary>The monitors as the remote screen protocol lists them (same numbering as capture).</summary>
public static class WindowsMonitors
{
    public static IReadOnlyList<MonitorEntry> Entries() =>
        DxgiDuplicationSet.ListMonitors().Select(m =>
        {
            var primary = m.Rect.X == 0 && m.Rect.Y == 0;
            return new MonitorEntry(m.Index, $"Monitor {m.Index + 1} — {m.Rect.Width}×{m.Rect.Height}{(primary ? " (main)" : "")}",
                m.Rect.Width, m.Rect.Height, primary, m.Rect.X, m.Rect.Y);
        }).ToList();

    /// <summary>Where a scope lies on the Windows desktop; null if that monitor or window is gone.</summary>
    public static OutputRect? Area(ScreenScope scope)
    {
        if (scope.WindowHandle is { } hwnd)
            return WindowEnumerator.TryGetWindowClientArea(hwnd, out var rect) ? rect : null;
        var all = DxgiDuplicationSet.ListMonitors();
        if (all.Count == 0) return null;
        if (scope.MonitorIndex is { } i) return all.FirstOrDefault(m => m.Index == i)?.Rect;
        return PointerMath.Bounds(all.Select(m => m.Rect).ToList());
    }
}

/// <summary>Puts a viewer's input into this PC with SendInput. Windows itself refuses injection into windows of
/// higher integrity (elevated apps, UAC) and the secure desktop.</summary>
public sealed class SendInputInjector(Func<ScreenScope, OutputRect?>? areaOf = null) : IInputInjector
{
    private readonly Func<ScreenScope, OutputRect?> _areaOf = areaOf ?? WindowsMonitors.Area;
    private ScreenScope _scope = ScreenScope.AllMonitors;
    private OutputRect? _area;

    public void SetArea(ScreenScope scope)
    {
        _scope = scope;
        try { _area = _areaOf(scope); }
        catch (Exception) { _area = null; }
    }

    private static OutputRect VirtualScreen() => new(
        Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

    public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta)
    {
        OutputRect? liveArea = _area;
        if (_scope.Kind == CaptureSourceKind.Window)
        {
            // Re-query GetClientRect + ClientToScreen so moving/resizing the app window keeps input aligned.
            try { liveArea = _areaOf(_scope); }
            catch (Exception) { liveArea = null; }
            if (liveArea == null) return; // window minimized or closed: drop safely instead of clicking background
        }
        var vs = VirtualScreen();
        Send(BuildPointer(action, x, y, button, delta, liveArea ?? vs, vs));
    }

    public void Key(int vk, int scan, bool down, bool extended)
    {
        if (scan == 0) scan = (int)Native.MapVirtualKey((uint)vk, 0); // MAPVK_VK_TO_VSC, this PC's layout
        Send([BuildKey(vk, scan, down, extended)]);
    }

    private static void Send(Native.INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>()); // 0 = blocked (UIPI): nothing to do
    }

    internal static Native.INPUT[] BuildPointer(PointerAction action, int x, int y, MouseButton button, int delta, OutputRect area, OutputRect virtualScreen)
    {
        if (action is PointerAction.Wheel or PointerAction.HWheel)
            return [Mouse(0, 0, unchecked((uint)delta), action == PointerAction.Wheel ? Native.MOUSEEVENTF_WHEEL : Native.MOUSEEVENTF_HWHEEL)];
        // A release happens where the pointer already is (the viewer's move comes first): no move, so lifting a held
        // button at stop or during host-mouse priority never yanks the host's own cursor.
        var (ax, ay) = action == PointerAction.Up ? (0, 0) : PointerMath.ToAbsolute(x, y, area, virtualScreen);
        var flags = action == PointerAction.Up ? 0u : Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
        uint data = 0;
        if (action is PointerAction.Down or PointerAction.Up)
        {
            var down = action == PointerAction.Down;
            flags |= button switch
            {
                MouseButton.Left => down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP,
                MouseButton.Right => down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP,
                MouseButton.Middle => down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP,
                _ => down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP,
            };
            if (button is MouseButton.X1 or MouseButton.X2) data = button == MouseButton.X1 ? 1u : 2u;
        }
        return [Mouse(ax, ay, data, flags)];
    }

    internal static Native.INPUT BuildKey(int vk, int scan, bool down, bool extended) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = (extended ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : Native.KEYEVENTF_KEYUP),
            },
        },
    };

    private static Native.INPUT Mouse(int x, int y, uint data, uint flags) => new()
    {
        type = Native.INPUT_MOUSE,
        U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } },
    };
}
