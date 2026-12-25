using System.Collections.Concurrent;
using System.Diagnostics;

namespace Ferry.Core.Tests;

/// <summary>Reports reach listeners on another thread, in order, and a bad or slow listener never hurts the sender.</summary>
public class EventPumpTests
{
    [Fact]
    public async Task Reports_arrive_in_order()
    {
        var pump = new EventPump<int>();
        var got = new ConcurrentQueue<int>();
        var done = new TaskCompletionSource();
        Action<int> handler = i => { got.Enqueue(i); if (i == 49) done.TrySetResult(); };
        for (var i = 0; i < 50; i++) pump.Publish(i, handler);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Enumerable.Range(0, 50), got.ToArray());
    }

    [Fact]
    public void A_slow_listener_does_not_hold_up_the_publisher()
    {
        var pump = new EventPump<int>();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        Action<int> slow = _ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) pump.Publish(i, slow);
        sw.Stop();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"publishing waited {sw.Elapsed}");
        release.Set();
    }

    [Fact]
    public async Task A_throwing_listener_does_not_reach_the_publisher_or_the_next_listener()
    {
        var pump = new EventPump<int>();
        var got = new ConcurrentQueue<int>();
        var done = new TaskCompletionSource();
        Action<int> listener = _ => throw new InvalidOperationException("boom");
        listener += i => { got.Enqueue(i); if (i == 2) done.TrySetResult(); };
        pump.Publish(1, listener);
        pump.Publish(2, listener);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2], got.ToArray());
    }

    [Fact]
    public async Task A_pump_that_went_idle_still_delivers_the_next_report()
    {
        var pump = new EventPump<int>();
        var got = new ConcurrentQueue<int>();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        Action<int> listener = i => { got.Enqueue(i); (i == 1 ? first : second).TrySetResult(); };
        pump.Publish(1, listener);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50); // the loop has drained and gone idle by now
        pump.Publish(2, listener);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2], got.ToArray());
    }

    [Fact]
    public async Task No_report_is_left_behind_when_the_pump_stops_and_starts_all_the_time()
    {
        var pump = new EventPump<int>();
        for (var i = 0; i < 20_000; i++)
        {
            var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<int> listener = _ => got.TrySetResult();
            pump.Publish(i, listener); // often just as the loop from the last one is stopping
            await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Nothing_is_delivered_when_nobody_listened_then()
    {
        var pump = new EventPump<int>();
        pump.Publish(1, null);
        var got = new ConcurrentQueue<int>();
        var done = new TaskCompletionSource();
        Action<int> listener = i => { got.Enqueue(i); done.TrySetResult(); };
        pump.Publish(2, listener);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([2], got.ToArray());
    }
}
