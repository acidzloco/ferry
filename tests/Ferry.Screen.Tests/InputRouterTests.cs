using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Tests;

public sealed class FakeInjector : IInputInjector
{
    public List<string> Calls { get; } = [];
    public ScreenScope? Area { get; private set; }
    public void SetArea(ScreenScope scope) { Area = scope; Calls.Add($"area {scope.MonitorIndex?.ToString() ?? "all"}"); }
    public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta) =>
        Calls.Add(action switch
        {
            PointerAction.Move => $"move {x},{y}",
            PointerAction.Wheel or PointerAction.HWheel => $"{action.ToString().ToLowerInvariant()} {delta}",
            _ => $"{action.ToString().ToLowerInvariant()} {button} {x},{y}",
        });
    public void Key(int vk, int scan, bool down, bool extended) => Calls.Add($"key {vk:X2} {(down ? "down" : "up")}{(extended ? " ext" : "")}");
}

public class InputRouterTests
{
    [Fact]
    public void Left_and_right_versions_of_a_key_are_held_and_lifted_separately()
    {
        var inj = new FakeInjector();
        var r = new InputRouter(inj);
        r.Enable(ScreenScope.AllMonitors);
        r.Offer(new Key(0x11, 0, true, false), 0);   // left Ctrl
        r.Offer(new Key(0x11, 0, true, true), 0);    // right Ctrl
        r.Offer(new Key(0x0D, 0, true, false), 0);   // Enter
        r.Offer(new Key(0x0D, 0, false, true), 0);   // numpad Enter up: never went down → not sent
        r.Pump(0);
        r.Disable();
        Assert.Equal(["area all", "key 11 down", "key 11 down ext", "key 0D down"], inj.Calls.Take(4));
        Assert.Equal(["key 0D up", "key 11 up", "key 11 up ext"], inj.Calls.Skip(4).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_host_mouse_note_never_waits_for_an_injection_in_progress()
    {
        InputRouter? r = null;
        var noted = false;
        var inj = new BlockingInjector(() => noted = Task.Run(() => r!.HostMouseMoved(1)).Wait(TimeSpan.FromSeconds(2)));
        r = new InputRouter(inj);
        r.Enable(ScreenScope.AllMonitors);
        r.Offer(new Pointer(PointerAction.Move, 1, 1, MouseButton.Left, 0), 0);
        r.Pump(0); // injecting: the low-level mouse hook fires from inside SendInput
        Assert.True(noted);
        r.Offer(new Pointer(PointerAction.Move, 2, 2, MouseButton.Left, 0), 100);
        r.Pump(100); // within the grace: dropped
        Assert.Single(inj.Moves);
    }

    private sealed class BlockingInjector(Action onPointer) : IInputInjector
    {
        public List<string> Moves { get; } = [];
        public void SetArea(ScreenScope scope) { }
        public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta) { Moves.Add($"{x},{y}"); onPointer(); }
        public void Key(int vk, int scan, bool down, bool extended) { }
    }

    private readonly FakeInjector _inj = new();
    private readonly InputRouter _r;
    private long _now = 1000;

    public InputRouterTests()
    {
        _r = new InputRouter(_inj);
        _r.Enable(ScreenScope.AllMonitors);
        _inj.Calls.Clear();
    }

    private InputOffer Offer(ScreenMessage m) => _r.Offer(m, _now);
    private void PumpAll() { while (_r.Pump(_now) is { } wait) _now += wait; }
    private static Pointer Move(int x, int y) => new(PointerAction.Move, x, y, MouseButton.Left, 0);

    [Fact]
    public void Nothing_reaches_the_host_before_control_is_enabled()
    {
        var r = new InputRouter(_inj);
        Assert.Equal(InputOffer.Dropped, r.Offer(Move(1, 1), 0));
        Assert.Equal(InputOffer.Dropped, r.Offer(new Key(0x41, 0, true, false), 0));
        Assert.Null(r.Pump(0));
        Assert.Empty(_inj.Calls);
    }

    [Fact]
    public void Enable_sets_the_area_and_events_are_injected_in_order()
    {
        var r = new InputRouter(_inj);
        r.Enable(new ScreenScope(1));
        r.Offer(new Pointer(PointerAction.Down, 10, 20, MouseButton.Left, 0), 0);
        r.Offer(new Pointer(PointerAction.Up, 10, 20, MouseButton.Left, 0), 0);
        r.Offer(new Key(0x41, 0, true, false), 0);
        r.Offer(new Key(0x41, 0, false, false), 0);
        while (r.Pump(0) is { } w) Assert.True(w > 0);
        Assert.Equal(["area 1", "down Left 10,20", "up Left 10,20", "key 41 down", "key 41 up"], _inj.Calls);
    }

    [Fact]
    public void Coordinates_are_clamped_and_bad_values_dropped()
    {
        Offer(Move(-5, 70000));
        PumpAll();
        Assert.Equal(["move 0,65535"], _inj.Calls);
        _inj.Calls.Clear();
        Assert.Equal(InputOffer.Dropped, Offer(new Pointer((PointerAction)9, 1, 1, MouseButton.Left, 0)));
        Assert.Equal(InputOffer.Dropped, Offer(new Pointer(PointerAction.Down, 1, 1, (MouseButton)7, 0)));
        Assert.Equal(InputOffer.Dropped, Offer(new Key(0, 0, true, false)));
        Assert.Equal(InputOffer.Dropped, Offer(new Key(255, 0, true, false)));
        Assert.Equal(InputOffer.Dropped, Offer(new Key(0x41, 0x10000, true, false)));
        Assert.Equal(InputOffer.Dropped, Offer(new Pointer(PointerAction.Wheel, 1, 1, MouseButton.Left, 0)));
        Offer(new Pointer(PointerAction.Wheel, 1, 1, MouseButton.Left, 99999));
        Offer(new Pointer(PointerAction.HWheel, 1, 1, MouseButton.Left, -99999));
        PumpAll();
        Assert.Equal(["wheel 1200", "hwheel -1200"], _inj.Calls);
    }

    [Fact]
    public void Moves_coalesce_and_are_paced_to_about_60_per_second()
    {
        Offer(Move(1, 1));
        Assert.Null(_r.Pump(_now)); // first move goes at once
        Offer(Move(2, 2));
        Offer(Move(3, 3));
        Offer(Move(4, 4)); // the queued moves collapse into the latest
        var wait = _r.Pump(_now + 5);
        Assert.Equal(11, wait); // 16 ms after the first
        Assert.Null(_r.Pump(_now + 16));
        Assert.Equal(["move 1,1", "move 4,4"], _inj.Calls);
    }

    [Fact]
    public void A_click_after_moves_keeps_its_place_and_its_own_position()
    {
        Offer(Move(1, 1));
        _r.Pump(_now);
        Offer(Move(2, 2));
        Offer(new Pointer(PointerAction.Down, 9, 9, MouseButton.Left, 0));
        Offer(Move(3, 3));
        PumpAll();
        Assert.Equal(["move 1,1", "move 2,2", "down Left 9,9", "move 3,3"], _inj.Calls);
    }

    [Fact]
    public void Release_all_lifts_every_held_key_and_button_once()
    {
        Offer(new Key(0xA2, 0, true, false)); // left Ctrl
        Offer(new Key(0x25, 0, true, true));  // Left arrow (extended)
        Offer(new Key(0x41, 0, true, false));
        Offer(new Key(0x41, 0, false, false));
        Offer(new Pointer(PointerAction.Down, 5, 6, MouseButton.Right, 0));
        PumpAll();
        _inj.Calls.Clear();
        _r.ReleaseAll();
        Assert.Equal(3, _inj.Calls.Count);
        Assert.Contains("key A2 up", _inj.Calls);
        Assert.Contains("key 25 up ext", _inj.Calls);
        Assert.Contains("up Right 5,6", _inj.Calls);
        _inj.Calls.Clear();
        _r.ReleaseAll();
        Assert.Empty(_inj.Calls);
    }

    [Fact]
    public void The_viewers_release_all_message_is_applied_in_order_after_what_came_before()
    {
        Offer(new Key(0x10, 0, true, false));
        PumpAll();
        Offer(new Pointer(PointerAction.Down, 3, 4, MouseButton.Left, 0)); // still queued when the release arrives
        Assert.Equal(InputOffer.Queued, Offer(new ReleaseAll()));
        Offer(new Key(0x42, 0, true, false)); // after the release: stays held
        PumpAll();
        Assert.Equal(["key 10 down", "down Left 3,4"], _inj.Calls.Take(2));
        Assert.Contains("key 10 up", _inj.Calls);
        Assert.Contains("up Left 3,4", _inj.Calls);
        Assert.Equal("key 42 down", _inj.Calls[^1]);
    }

    [Fact]
    public void A_release_all_on_a_full_queue_still_lifts_everything()
    {
        Offer(new Key(0x10, 0, true, false));
        PumpAll();
        for (var i = 0; i < InputRouter.QueueLimit; i++) Offer(new Key(0x41, 0, true, false));
        Assert.Equal(InputOffer.Queued, Offer(new ReleaseAll()));
        Assert.Contains("key 10 up", _inj.Calls);
        Assert.Null(_r.Pump(_now)); // the queue was dropped
    }

    [Fact]
    public void Disable_releases_and_then_drops_everything()
    {
        Offer(new Key(0x11, 0, true, false));
        PumpAll();
        Offer(new Key(0x43, 0, true, false)); // queued, never applied
        _r.Disable();
        Assert.Equal(["key 11 down", "key 11 up"], _inj.Calls);
        Assert.Null(_r.Pump(_now));
        Assert.Equal(InputOffer.Dropped, Offer(new Key(0x43, 0, true, false)));
        Assert.False(_r.Enabled);
    }

    [Fact]
    public void Up_of_something_not_held_is_not_sent()
    {
        Offer(new Key(0x41, 0, false, false));
        Offer(new Pointer(PointerAction.Up, 1, 1, MouseButton.Left, 0));
        PumpAll();
        Assert.Empty(_inj.Calls);
    }

    [Fact]
    public void A_full_queue_is_a_flood()
    {
        for (var i = 0; i < InputRouter.QueueLimit; i++)
            Assert.Equal(InputOffer.Queued, Offer(new Key(0x41, 0, i % 2 == 0, false)));
        Assert.Equal(InputOffer.Flood, Offer(new Key(0x41, 0, true, false)));
        // A move still coalesces into... nothing: it is a new item, so also a flood.
        Assert.Equal(InputOffer.Flood, Offer(Move(1, 1)));
    }

    [Fact]
    public void The_host_users_own_mouse_wins_for_half_a_second()
    {
        Offer(new Pointer(PointerAction.Down, 1, 1, MouseButton.Left, 0));
        PumpAll();
        _inj.Calls.Clear();
        _r.HostMouseMoved(_now);
        Offer(Move(5, 5));
        Offer(new Pointer(PointerAction.Down, 5, 5, MouseButton.Right, 0));
        Offer(new Pointer(PointerAction.Wheel, 5, 5, MouseButton.Left, 120));
        Offer(new Key(0x41, 0, true, false)); // keys are not affected
        Offer(new Pointer(PointerAction.Up, 5, 5, MouseButton.Left, 0)); // a held button can always be lifted
        Offer(new Pointer(PointerAction.Up, 5, 5, MouseButton.Right, 0)); // its down was dropped: no up either
        PumpAll();
        Assert.Equal(["key 41 down", "up Left 5,5"], _inj.Calls);
        _inj.Calls.Clear();
        _now += 500;
        Offer(Move(6, 6));
        PumpAll();
        Assert.Equal(["move 6,6"], _inj.Calls);
    }

    [Theory]
    [InlineData(0xA2, 0xA4)] // left Ctrl + left Alt
    [InlineData(0x11, 0x12)] // generic Ctrl + Alt
    [InlineData(0xA3, 0xA5)] // right Ctrl + right Alt
    public void Ctrl_alt_delete_is_never_generated(int ctrl, int alt)
    {
        Offer(new Key(ctrl, 0, true, false));
        Offer(new Key(alt, 0, true, false));
        Offer(new Key(0x2E, 0, true, true));
        Offer(new Key(0x2E, 0, false, true));
        PumpAll();
        Assert.DoesNotContain(_inj.Calls, c => c.StartsWith("key 2E"));
        _r.ReleaseAll();
        _inj.Calls.Clear();
        Offer(new Key(0x2E, 0, true, true)); // Delete alone is fine
        PumpAll();
        Assert.Equal(["key 2E down ext"], _inj.Calls);
    }

    [Fact]
    public void A_new_area_releases_held_input_first()
    {
        Offer(new Pointer(PointerAction.Down, 1, 1, MouseButton.Left, 0));
        PumpAll();
        _inj.Calls.Clear();
        _r.SetArea(new ScreenScope(0));
        Assert.Equal(["up Left 1,1", "area 0"], _inj.Calls);
    }
}
