using System.Runtime.InteropServices;
using Ferry.Screen.Host;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Input;

namespace Ferry.Screen.Tests;

/// <summary>A shared window with a real menu: the viewer sees it, sharp, and clicks land where the picture shows.</summary>
public sealed partial class WindowMenuTests
{
    private const uint Popup = 0x80000000, Caption = 0x90CF0000, NoActivateTopmost = 0x08000008;

    /// <summary>-1 = an old app that Windows stretches, -2 = one scaling for all monitors (MT4), -4 = per monitor.</summary>
    [Theory, InlineData(-1), InlineData(-2), InlineData(-4)]
    public void A_shared_window_is_pixel_exact_and_shows_its_menu_but_not_other_windows(int appScaling)
    {
        var scalingBefore = SetThreadDpiAwarenessContext(-4); // as Ferry itself runs
        nint window = 0, other = 0;
        using var ready = new ManualResetEventSlim();
        using var open = new ManualResetEventSlim();
        var quit = false;
        var ui = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(appScaling);
            window = CreateWindowEx(NoActivateTopmost, "STATIC", "Ferry menu test", Caption, 200, 200, 701, 501, 0, 0, 0, 0);
            // Same program, same thread, on top of it, but not a part of it.
            other = CreateWindowEx(NoActivateTopmost, "STATIC", "Ferry other test", Popup | 0x10000000, 640, 420, 120, 120, 0, 0, 0, 0);
            ready.Set();
            while (!Volatile.Read(ref quit))
            {
                while (PeekMessage(out var m, 0, 0, 0, 1)) DispatchMessage(ref m);
                if (open.IsSet)
                {
                    open.Reset();
                    var menu = CreatePopupMenu();
                    for (var i = 1; i < 9; i++) AppendMenu(menu, 0, i, $"Menu item {i}");
                    TrackPopupMenu(menu, 0x100, 300, 300, 0, window, 0);
                }
                Thread.Sleep(5);
            }
            DestroyWindow(other);
            DestroyWindow(window);
        }) { IsBackground = true };
        ui.Start();
        try
        {
            Assert.True(ready.Wait(5000));
            Thread.Sleep(300);
            Assert.True(WindowEnumerator.TryGetWindowFrame(window, out var frame));
            Assert.Equal(frame, WindowsMonitors.Area(ScreenScope.ForWindow(window))); // clicks use the picture's rectangle
            using var capture = new WindowCapture(ScreenScope.ForWindow(window));
            Assert.Equal((frame.Width & ~1, frame.Height & ~1), (capture.Width, capture.Height));

            var before = Grab(capture);
            Assert.Empty(WindowPopups.Of(window));

            open.Set();
            nint menuWindow = 0;
            Assert.True(SpinWait.SpinUntil(() => WindowPopups.Of(window) is [var m] && (menuWindow = m) != 0, 3000), "the menu was not found");
            Assert.Empty(WindowPopups.Of(other)); // the menu is not the other window's
            Assert.True(WindowEnumerator.TryGetWindowFrame(menuWindow, out var menu));
            Thread.Sleep(300);
            var during = Grab(capture);
            Assert.InRange(Changed(before, during, capture.Width, menu, frame), 3, 100);
            // The menu fills its whole place: no black where Windows stretches the app.
            var corner = ((menu.Y - frame.Y + menu.Height - 12) * capture.Width + menu.X - frame.X + menu.Width - 12) * 4;
            Assert.True(during[corner] > 100, "the menu is drawn in the wrong size");

            PostMessage(window, 0x1F, 0, 0); // WM_CANCELMODE closes the menu
            Assert.True(SpinWait.SpinUntil(() => WindowPopups.Of(window).Count == 0, 3000));
            Assert.Equal(0, Changed(before, Grab(capture), capture.Width, menu, frame));
        }
        finally
        {
            PostMessage(window, 0x1F, 0, 0);
            Volatile.Write(ref quit, true);
            ui.Join(3000);
            SetThreadDpiAwarenessContext(scalingBefore);
        }
    }

    private static byte[] Grab(WindowCapture capture)
    {
        byte[]? last = null;
        for (var i = 0; i < 15; i++)
        {
            if (capture.Next(TimeSpan.FromMilliseconds(40)) is { } f) last = f.Bgra.ToArray();
            Thread.Sleep(20);
        }
        return last ?? throw new InvalidOperationException("no picture");
    }

    /// <summary>Percent of the pixels that differ where the menu is.</summary>
    private static int Changed(byte[] a, byte[] b, int width, OutputRect menu, OutputRect frame)
    {
        int n = 0, all = 0;
        for (var y = menu.Y - frame.Y; y < menu.Y - frame.Y + menu.Height; y++)
            for (var x = menu.X - frame.X; x < menu.X - frame.X + menu.Width; x++, all++)
            {
                var i = (y * width + x) * 4;
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 30) n++;
            }
        return (int)Math.Ceiling(n * 100.0 / all);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nint id, string text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out MSG m, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref MSG m);
}
