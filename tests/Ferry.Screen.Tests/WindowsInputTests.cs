using System.Runtime.InteropServices;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Input;

namespace Ferry.Screen.Tests;

public class PointerMathTests
{
    [Fact]
    public void The_primary_monitor_alone_maps_end_to_end()
    {
        var screen = new OutputRect(0, 0, 1920, 1080);
        Assert.Equal((0, 0), PointerMath.ToAbsolute(0, 0, screen, screen));
        Assert.Equal((65535, 65535), PointerMath.ToAbsolute(65535, 65535, screen, screen));
    }

    [Fact]
    public void A_second_monitor_on_the_right_maps_into_its_part_of_the_virtual_desktop()
    {
        var virtualScreen = new OutputRect(0, 0, 1920 + 2560, 1440);
        var second = new OutputRect(1920, 0, 2560, 1440);
        var (x, y) = PointerMath.ToAbsolute(0, 0, second, virtualScreen);
        Assert.Equal((int)Math.Round(1920 * 65535.0 / (4480 - 1)), x); // the left edge of monitor 2, not of the primary
        Assert.Equal(0, y);
        Assert.Equal((65535, 65535), PointerMath.ToAbsolute(65535, 65535, second, virtualScreen));
    }

    [Fact]
    public void A_monitor_left_of_the_primary_with_negative_coordinates_works()
    {
        var virtualScreen = new OutputRect(-1920, -200, 3840, 1280);
        var left = new OutputRect(-1920, -200, 1920, 1080);
        Assert.Equal((0, 0), PointerMath.ToAbsolute(0, 0, left, virtualScreen));
        var (x, _) = PointerMath.ToAbsolute(65535, 0, left, virtualScreen);
        Assert.Equal((int)Math.Round(1919 * 65535.0 / 3839), x); // the last column of the left monitor
    }

    [Fact]
    public void The_bounding_box_of_all_monitors_is_the_area_for_all_monitors()
    {
        var monitors = new[] { new OutputRect(0, 0, 1920, 1080), new OutputRect(1920, -360, 2560, 1440) };
        Assert.Equal(new OutputRect(0, -360, 4480, 1440), PointerMath.Bounds(monitors));
    }
}

public class SendInputBuildTests
{
    private static readonly OutputRect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void The_input_struct_has_the_size_windows_expects() =>
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<Native.INPUT>());

    [Fact]
    public void Every_pointer_event_is_absolute_on_the_virtual_desktop()
    {
        var move = Assert.Single(SendInputInjector.BuildPointer(PointerAction.Move, 100, 100, MouseButton.Left, 0, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK, move.U.mi.dwFlags);

        var down = Assert.Single(SendInputInjector.BuildPointer(PointerAction.Down, 100, 100, MouseButton.Right, 0, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK | Native.MOUSEEVENTF_RIGHTDOWN, down.U.mi.dwFlags);

        var x2 = Assert.Single(SendInputInjector.BuildPointer(PointerAction.Up, 1, 1, MouseButton.X2, 0, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_XUP, x2.U.mi.dwFlags & Native.MOUSEEVENTF_XUP);
        Assert.Equal(2u, x2.U.mi.mouseData);
    }

    [Fact]
    public void A_button_release_does_not_move_the_pointer()
    {
        // Lifting a held button at stop / during host-mouse priority must not yank the host's cursor away.
        var up = Assert.Single(SendInputInjector.BuildPointer(PointerAction.Up, 60000, 60000, MouseButton.Left, 0, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_LEFTUP, up.U.mi.dwFlags);
    }

    [Fact]
    public void Wheels_carry_their_delta_and_do_not_move_the_pointer()
    {
        var wheel = Assert.Single(SendInputInjector.BuildPointer(PointerAction.Wheel, 9, 9, MouseButton.Left, -120, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_WHEEL, wheel.U.mi.dwFlags);
        Assert.Equal(-120, (int)wheel.U.mi.mouseData);
        var h = Assert.Single(SendInputInjector.BuildPointer(PointerAction.HWheel, 9, 9, MouseButton.Left, 240, Screen, Screen));
        Assert.Equal(Native.MOUSEEVENTF_HWHEEL, h.U.mi.dwFlags);
    }

    [Fact]
    public void Extended_keys_get_the_extended_flag_and_key_up_its_flag()
    {
        var left = SendInputInjector.BuildKey(0x25, 0x4B, down: true, extended: true);
        Assert.Equal(Native.INPUT_KEYBOARD, left.type);
        Assert.Equal(0x25, left.U.ki.wVk);
        Assert.Equal(Native.KEYEVENTF_EXTENDEDKEY, left.U.ki.dwFlags);
        var up = SendInputInjector.BuildKey(0x41, 0x1E, down: false, extended: false);
        Assert.Equal(Native.KEYEVENTF_KEYUP, up.U.ki.dwFlags);
        Assert.Equal(0x1E, up.U.ki.wScan);
    }
}

public class HostInputGuardTests
{
    [Fact]
    public void Starts_and_stops_its_watcher_thread_without_hanging()
    {
        using var guard = new HostInputGuard();
        guard.Start(); // the hotkey may be taken by something else on a dev PC: either answer is fine here
        guard.Stop();
        guard.Start();
        guard.Stop();
        guard.Stop(); // twice is harmless
    }

    [Fact]
    public async Task A_watcher_thread_that_starts_too_slowly_is_abandoned_cleanly()
    {
        // Start gives up after its timeout; the late thread must neither crash the process (it used to Set a disposed
        // event) nor stay behind holding the mouse hook and the hotkey with nobody able to stop it.
        using var late = new ManualResetEventSlim();
        using var guard = new HostInputGuard { StartTimeout = TimeSpan.FromMilliseconds(50), BeforeReady = () => late.Wait() };
        Assert.False(guard.Start());
        late.Set();
        for (var i = 0; i < 500 && guard.WatcherRunning; i++) await Task.Delay(20);
        Assert.False(guard.WatcherRunning);

        guard.BeforeReady = null;
        guard.StartTimeout = TimeSpan.FromSeconds(5);
        guard.Start(); // a normal start afterwards still works
        Assert.True(guard.WatcherRunning);
        guard.Stop();
        Assert.False(guard.WatcherRunning);
    }
}
