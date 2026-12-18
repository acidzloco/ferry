using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using AvKey = Avalonia.Input.Key;
using WireKey = Ferry.Screen.Protocol.Key;
using MouseButton = Ferry.Screen.Protocol.MouseButton;
using Pointer = Ferry.Screen.Protocol.Pointer;

namespace Ferry.App.Tests;

public class KeyMapTests
{
    [Theory]
    [InlineData(AvKey.A, PhysicalKey.A, 0x41, false)]
    [InlineData(AvKey.Z, PhysicalKey.Z, 0x5A, false)]
    [InlineData(AvKey.D0, PhysicalKey.Digit0, 0x30, false)]
    [InlineData(AvKey.F12, PhysicalKey.F12, 0x7B, false)]
    [InlineData(AvKey.Left, PhysicalKey.ArrowLeft, 0x25, true)]
    [InlineData(AvKey.Down, PhysicalKey.ArrowDown, 0x28, true)]
    [InlineData(AvKey.Home, PhysicalKey.Home, 0x24, true)]
    [InlineData(AvKey.End, PhysicalKey.End, 0x23, true)]
    [InlineData(AvKey.PageUp, PhysicalKey.PageUp, 0x21, true)]
    [InlineData(AvKey.Delete, PhysicalKey.Delete, 0x2E, true)]
    [InlineData(AvKey.Insert, PhysicalKey.Insert, 0x2D, true)]
    [InlineData(AvKey.Enter, PhysicalKey.Enter, 0x0D, false)]
    [InlineData(AvKey.Enter, PhysicalKey.NumPadEnter, 0x0D, true)]
    [InlineData(AvKey.RightCtrl, PhysicalKey.ControlRight, 0xA3, true)]
    [InlineData(AvKey.LeftCtrl, PhysicalKey.ControlLeft, 0xA2, false)]
    [InlineData(AvKey.RightAlt, PhysicalKey.AltRight, 0xA5, true)]
    [InlineData(AvKey.LeftShift, PhysicalKey.ShiftLeft, 0xA0, false)]
    [InlineData(AvKey.Divide, PhysicalKey.NumPadDivide, 0x6F, true)]
    [InlineData(AvKey.NumPad5, PhysicalKey.NumPad5, 0x65, false)]
    [InlineData(AvKey.OemComma, PhysicalKey.Comma, 0xBC, false)]
    [InlineData(AvKey.Escape, PhysicalKey.Escape, 0x1B, false)]
    [InlineData(AvKey.Space, PhysicalKey.Space, 0x20, false)]
    [InlineData(AvKey.Back, PhysicalKey.Backspace, 0x08, false)]
    [InlineData(AvKey.Tab, PhysicalKey.Tab, 0x09, false)]
    public void Avalonia_keys_map_to_windows_virtual_keys(AvKey key, PhysicalKey physical, int vk, bool extended) =>
        Assert.Equal((vk, extended), KeyMap.ToWindows(key, physical));

    [Fact]
    public void Unknown_keys_are_not_sent() => Assert.Null(KeyMap.ToWindows(AvKey.None, PhysicalKey.None));
}

public class ScreenViewerControlTests
{
    private static readonly MonitorList Two = new(
        [new MonitorEntry(0, "Monitor 1 — 1920×1080 (main)", 1920, 1080, true), new MonitorEntry(1, "Monitor 2 — 2560×1440", 2560, 1440, false)], -1, true);

    private sealed class World
    {
        public FakeConnection Connection { get; } = new();
        public ScreenViewerViewModel Vm { get; }

        public World()
        {
            Vm = new ScreenViewerViewModel(new ScreenViewerTarget("Trading PC", "192.168.1.20", 2122, "AA", null, null),
                _ => Connection, () => new FakeDecoder(), new FakeDialogs(), new ImmediateDispatcher(), _ => { });
        }

        public async Task StreamingAsync()
        {
            await Vm.StartAsync();
            await Connection.Frames.Writer.WriteAsync(new Ferry.Screen.Host.EncodedFrame(1, true, new byte[] { 1 }));
            await UntilAsync(() => Vm.PictureWidth == 4); // FakeDecoder pictures are 4×2
        }
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task The_picker_appears_only_when_the_host_offers_it_and_sends_the_choice()
    {
        var w = new World();
        await w.StreamingAsync();
        Assert.False(w.Vm.HasMonitorPicker);
        w.Connection.RaiseMonitors(Two);
        Assert.True(w.Vm.HasMonitorPicker);
        Assert.Equal(["All monitors", "Monitor 1 — 1920×1080 (main)", "Monitor 2 — 2560×1440"], w.Vm.MonitorNames);
        Assert.Equal(0, w.Vm.SelectedMonitorChoice);
        Assert.Empty(w.Connection.Selected); // showing the host's state sends nothing back

        w.Vm.SelectedMonitorChoice = 2;
        Assert.Equal([1], w.Connection.Selected);
        w.Connection.RaiseMonitors(Two with { Selected = 1 });
        Assert.Equal(2, w.Vm.SelectedMonitorChoice);
        Assert.Single(w.Connection.Selected);

        w.Connection.RaiseMonitors(Two with { CanChoose = false, Monitors = [] });
        Assert.False(w.Vm.HasMonitorPicker);
    }

    [Fact]
    public async Task Quick_choices_send_the_first_now_and_only_the_latest_after_half_a_second()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseMonitors(Two);
        w.Vm.SelectedMonitorChoice = 1;
        w.Vm.SelectedMonitorChoice = 2;
        w.Vm.SelectedMonitorChoice = 0;
        Assert.Equal([0], w.Connection.Selected);
        await UntilAsync(() => w.Connection.Selected.Count == 2);
        Assert.Equal([0, -1], w.Connection.Selected);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.Equal(2, w.Connection.Selected.Count);
    }

    [Fact]
    public async Task A_broken_monitor_list_from_the_host_shows_no_picker_and_does_not_crash()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseMonitors(new MonitorList(null!, -1, true));
        Assert.False(w.Vm.HasMonitorPicker);
        Assert.Equal(["All monitors"], w.Vm.MonitorNames);
    }

    [Fact]
    public async Task After_a_monitor_switch_input_maps_to_the_new_picture_shape_at_once()
    {
        var w = new World();
        await w.StreamingAsync(); // a 4×2 picture: in a 400×100 box it has 100 px bars left and right
        w.Connection.RaiseControl(new ControlState(true, null));
        Assert.False(w.Vm.PointerInput(PointerAction.Down, 50, 50, 400, 100, MouseButton.Left));
        w.Connection.RaiseConfig(new VideoConfig("h264", 2560, 640, 30, 4_000_000)); // the host switched: now 4:1
        Assert.True(w.Vm.PointerInput(PointerAction.Down, 50, 50, 400, 100, MouseButton.Left)); // no bars any more
    }

    [Fact]
    public async Task Without_control_nothing_is_sent()
    {
        var w = new World();
        await w.StreamingAsync();
        Assert.False(w.Vm.PointerInput(PointerAction.Down, 200, 50, 400, 100, MouseButton.Left));
        Assert.False(w.Vm.KeyInput(0x41, false, true));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(w.Connection.Inputs);
    }

    [Fact]
    public async Task With_control_the_picture_area_is_mapped_and_the_black_bars_send_nothing()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseControl(new ControlState(true, null));
        Assert.True(w.Vm.IsControlAllowed);
        Assert.Contains("Control on", w.Vm.ControlText);

        // A 4×2 picture in a 400×100 box: shown 200×100 with 100 px bars left and right.
        Assert.False(w.Vm.PointerInput(PointerAction.Down, 50, 50, 400, 100, MouseButton.Left));
        Assert.False(w.Vm.KeyInput(0x41, false, true)); // the pointer isn't over the picture: keys stay here
        Assert.True(w.Vm.PointerInput(PointerAction.Move, 200, 50, 400, 100));
        Assert.True(w.Vm.PointerInput(PointerAction.Down, 200, 50, 400, 100, MouseButton.Right));
        Assert.True(w.Vm.PointerInput(PointerAction.Move, 390, 50, 400, 100)); // dragging past the edge: clamped
        Assert.True(w.Vm.PointerInput(PointerAction.Up, 390, 50, 400, 100, MouseButton.Right));
        Assert.True(w.Vm.KeyInput(0x25, true, true));
        await UntilAsync(() => w.Connection.Inputs.Count >= 5);
        var sent = w.Connection.Inputs.ToList();
        Assert.Equal(new Pointer(PointerAction.Move, 32768, 32768, MouseButton.Left, 0), sent[0]);
        Assert.Equal(new Pointer(PointerAction.Down, 32768, 32768, MouseButton.Right, 0), sent[1]);
        Assert.Contains(new Pointer(PointerAction.Move, 65535, 32768, MouseButton.Left, 0), sent);
        Assert.Contains(new Pointer(PointerAction.Up, 65535, 32768, MouseButton.Right, 0), sent);
        Assert.Equal(new WireKey(0x25, 0, true, true), sent[^1]);
    }

    [Fact]
    public async Task Losing_focus_or_leaving_with_keys_held_releases_everything_but_keeps_control()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseControl(new ControlState(true, null));
        w.Vm.PointerInput(PointerAction.Move, 200, 50, 400, 100);
        w.Vm.KeyInput(0xA2, false, true);
        w.Vm.PointerLeft();
        await UntilAsync(() => w.Connection.Inputs.Any(m => m is ReleaseAll));
        Assert.True(w.Vm.IsControlAllowed);

        w.Vm.FocusLost();
        await UntilAsync(() => w.Connection.Inputs.Count(m => m is ReleaseAll) == 2);
    }

    [Fact]
    public async Task Enter_and_numpad_Enter_are_tracked_apart_so_leaving_still_lifts_the_one_held()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseControl(new ControlState(true, null));
        w.Vm.PointerInput(PointerAction.Move, 200, 50, 400, 100);
        w.Vm.KeyInput(0x0D, false, true);  // Enter down
        w.Vm.KeyInput(0x0D, true, true);   // numpad Enter down
        w.Vm.KeyInput(0x0D, false, false); // Enter up: numpad Enter still held on the host
        w.Vm.PointerLeft();
        await UntilAsync(() => w.Connection.Inputs.Any(m => m is ReleaseAll));
    }

    [Theory]
    [InlineData(RawInputModifiers.None, false)]
    [InlineData(RawInputModifiers.LeftMouseButton, true)]
    [InlineData(RawInputModifiers.RightMouseButton, true)]
    [InlineData(RawInputModifiers.MiddleMouseButton, true)]
    [InlineData(RawInputModifiers.XButton1MouseButton, true)]
    [InlineData(RawInputModifiers.XButton2MouseButton, true)]
    public void The_pointer_stays_captured_while_any_button_is_held(RawInputModifiers held, bool expected) =>
        Assert.Equal(expected, ScreenViewerWindow.AnyButtonHeld(new PointerPointProperties(held, PointerUpdateKind.Other)));

    [Fact]
    public async Task When_the_host_stops_control_the_viewer_says_why_and_sends_nothing_more()
    {
        var w = new World();
        await w.StreamingAsync();
        w.Connection.RaiseControl(new ControlState(true, null));
        w.Connection.RaiseControl(new ControlState(false, "stop hotkey"));
        Assert.False(w.Vm.IsControlAllowed);
        Assert.Contains("Ctrl+Alt+F12", w.Vm.ControlText);
        Assert.False(w.Vm.PointerInput(PointerAction.Move, 200, 50, 400, 100));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(w.Connection.Inputs);
    }

    [AvaloniaFact]
    public async Task The_window_shows_the_picker_and_the_control_chip_and_clicks_in_the_bars_do_nothing()
    {
        var w = new World();
        var window = new ScreenViewerWindow { DataContext = w.Vm, Width = 800, Height = 300 };
        window.Show();
        await w.StreamingAsync();
        Dispatcher.UIThread.RunJobs();
        var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "MonitorPicker");
        var chip = window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "ControlChip");
        Assert.False(picker.IsVisible);
        Assert.False(chip.IsVisible);

        w.Connection.RaiseMonitors(Two);
        w.Connection.RaiseControl(new ControlState(true, null));
        Dispatcher.UIThread.RunJobs();
        Assert.True(picker.IsVisible);
        Assert.True(chip.IsVisible);

        var host = window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "PictureHost");
        var origin = host.TranslatePoint(new Point(0, 0), window)!.Value;
        // The 4×2 picture fills the host's height: a click near the left edge is in the black bar.
        window.MouseDown(origin + new Point(2, host.Bounds.Height / 2), Avalonia.Input.MouseButton.Left);
        window.MouseUp(origin + new Point(2, host.Bounds.Height / 2), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(w.Connection.Inputs);

        var centre = origin + new Point(host.Bounds.Width / 2, host.Bounds.Height / 2);
        window.MouseDown(centre, Avalonia.Input.MouseButton.Left);
        window.MouseUp(centre, Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        await UntilAsync(() => w.Connection.Inputs.OfType<Pointer>().Any(p => p.Action == PointerAction.Up));
        Assert.Contains(w.Connection.Inputs.OfType<Pointer>(), p => p is { Action: PointerAction.Down, X: 32768 });
        window.Close();
    }
}
