using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

public class ViewportMapTests
{
    [Fact]
    public void A_picture_that_fills_the_box_maps_corners_to_the_ends()
    {
        Assert.Equal((0, 0), ViewportMap.ToPicture(0, 0, 1920, 1080, 1920, 1080));
        Assert.Equal((65535, 65535), ViewportMap.ToPicture(1920, 1080, 1920, 1080, 1920, 1080));
        Assert.Equal((32768, 32768), ViewportMap.ToPicture(960, 540, 1920, 1080, 1920, 1080));
    }

    [Fact]
    public void Black_bars_send_nothing()
    {
        // 16:9 picture in a 2000×1080 box: 40 px bars left and right.
        Assert.Null(ViewportMap.ToPicture(39, 500, 2000, 1080, 1920, 1080));
        Assert.Null(ViewportMap.ToPicture(1961, 500, 2000, 1080, 1920, 1080));
        Assert.Equal((0, 30340), ViewportMap.ToPicture(40, 500, 2000, 1080, 1920, 1080));
        // Bars above and below.
        Assert.Null(ViewportMap.ToPicture(500, 10, 1920, 1200, 1920, 1080));
    }

    [Fact]
    public void Clamped_mapping_keeps_a_drag_at_the_edge()
    {
        Assert.Equal((0, 65535), ViewportMap.ToPictureClamped(-50, 5000, 2000, 1080, 1920, 1080));
    }

    [Fact]
    public void No_picture_yet_maps_nothing()
    {
        Assert.Null(ViewportMap.ToPicture(10, 10, 0, 0, 1920, 1080));
        Assert.Null(ViewportMap.ToPicture(10, 10, 100, 100, 0, 0));
    }
}

public class ViewerInputQueueTests
{
    private readonly ViewerInputQueue _q = new();

    private List<ScreenMessage> Drain(ref long now)
    {
        var sent = new List<ScreenMessage>();
        while (true)
        {
            var (m, wait) = _q.Next(now);
            if (m != null) { sent.Add(m); continue; }
            if (wait is not { } w) return sent;
            now += w;
        }
    }

    [Fact]
    public void Moves_collapse_to_one_per_16_ms()
    {
        long now = 0;
        _q.Move(1, 1);
        Assert.IsType<Pointer>(_q.Next(now).Message);
        _q.Move(2, 2);
        _q.Move(3, 3);
        var (m, wait) = _q.Next(now + 4);
        Assert.Null(m);
        Assert.Equal(12, wait);
        var p = Assert.IsType<Pointer>(_q.Next(now + 16).Message);
        Assert.Equal((3, 3), (p.X, p.Y));
        var (none, noWait) = _q.Next(now + 100);
        Assert.Null(none);
        Assert.Null(noWait);
    }

    [Fact]
    public void A_click_flushes_the_pending_move_first()
    {
        long now = 0;
        _q.Move(1, 1);
        _q.Next(now);
        _q.Move(5, 5);
        _q.Post(new Pointer(PointerAction.Down, 6, 6, MouseButton.Left, 0));
        var sent = Drain(ref now);
        Assert.Equal(2, sent.Count);
        Assert.Equal(PointerAction.Move, ((Pointer)sent[0]).Action);
        Assert.Equal(PointerAction.Down, ((Pointer)sent[1]).Action);
    }

    [Fact]
    public void A_full_backlog_drops_and_then_releases_everything()
    {
        for (var i = 0; i < ViewerInputQueue.Limit; i++) Assert.True(_q.Post(new Key(0x41, 0, true, false)));
        Assert.False(_q.Post(new Key(0x42, 0, true, false)));
        Assert.True(_q.ReleasePending);
        long now = 0;
        _q.Next(now); // room again (for the release and the new key)
        _q.Next(now);
        Assert.True(_q.Post(new Key(0x43, 0, true, false)));
        var sent = Drain(ref now);
        Assert.IsType<ReleaseAll>(sent[^2]);
        Assert.Equal(0x43, ((Key)sent[^1]).Vk);
        Assert.False(_q.ReleasePending);
    }

    [Fact]
    public void Release_all_drops_queued_input_and_the_pending_move()
    {
        long now = 0;
        _q.Post(new Key(0x41, 0, true, false));
        _q.Move(9, 9);
        _q.ReleaseAll();
        var sent = Drain(ref now);
        Assert.IsType<ReleaseAll>(Assert.Single(sent));
    }

    [Fact]
    public void Clear_forgets_everything_without_sending()
    {
        long now = 0;
        _q.Post(new Key(0x41, 0, true, false));
        _q.Move(1, 1);
        _q.Clear();
        Assert.Empty(Drain(ref now));
    }
}

public class ViewerInputTests
{
    [Fact]
    public async Task Sends_in_order_on_a_background_loop_and_stops_quietly_when_sending_fails()
    {
        var sent = new System.Collections.Concurrent.ConcurrentQueue<ScreenMessage>();
        var fail = false;
        await using var input = new ViewerInput((m, _) =>
        {
            if (fail) throw new IOException("gone");
            sent.Enqueue(m);
            return Task.CompletedTask;
        });
        input.Post(new Key(0x41, 0, true, false));
        input.Post(new Key(0x41, 0, false, false));
        input.Move(10, 10);
        await WaitUntil(() => sent.Count == 3);
        Assert.Equal([true, false], sent.OfType<Key>().Select(k => k.Down));
        fail = true;
        input.Post(new Key(0x42, 0, true, false));
        await Task.Delay(100); // no exception escapes
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > 5000) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
