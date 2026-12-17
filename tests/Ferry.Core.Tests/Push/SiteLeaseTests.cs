using Ferry.Core.Push;

namespace Ferry.Core.Tests.Push;

public class SiteLeaseTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Only_one_holder_at_a_time_and_waiters_go_in_order()
    {
        var lease = new SiteLease();
        var first = await lease.AcquireAsync("one", CancellationToken.None);
        var second = lease.AcquireAsync("two", CancellationToken.None);
        var third = lease.AcquireAsync("three", CancellationToken.None);
        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        Assert.False(third.IsCompleted);

        await first.DisposeAsync();
        var h2 = await second.WaitAsync(Soon);
        Assert.Equal("two", lease.Holder?.What);
        Assert.False(third.IsCompleted);
        await h2.DisposeAsync();
        var h3 = await third.WaitAsync(Soon);
        Assert.Equal("three", lease.Holder?.What);
        await h3.DisposeAsync();
        Assert.Null(lease.Holder);
    }

    [Fact]
    public async Task Holder_is_visible_with_progress_and_raises_Changed()
    {
        var lease = new SiteLease();
        var changes = 0;
        lease.Changed += () => Interlocked.Increment(ref changes);
        var h = await lease.AcquireAsync("pushing a.pkg", CancellationToken.None);
        Assert.Equal(new LeaseHolder("pushing a.pkg", null), lease.Holder);
        h.Report(34);
        Assert.Equal(new LeaseHolder("pushing a.pkg", 34), lease.Holder);
        h.Rename("pushing b.pkg");
        Assert.Equal("pushing b.pkg", lease.Holder?.What);
        await h.DisposeAsync();
        Assert.Null(lease.Holder);
        Assert.Equal(4, changes); // acquire, report, rename, release
        await h.DisposeAsync(); // a second dispose does nothing
        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task A_cancelled_waiter_does_not_take_the_lease_later()
    {
        var lease = new SiteLease();
        var first = await lease.AcquireAsync("one", CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var waiter = lease.AcquireAsync("cancelled", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        await first.DisposeAsync();
        var next = await lease.AcquireAsync("next", CancellationToken.None).WaitAsync(Soon);
        Assert.Equal("next", lease.Holder?.What);
        await next.DisposeAsync();
    }

    [Fact]
    public async Task The_lease_is_released_when_its_holder_throws()
    {
        var lease = new SiteLease();
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await using var h = await lease.AcquireAsync("failing", CancellationToken.None);
            throw new IOException("boom");
        });
        Assert.Null(lease.Holder);
        await using var again = await lease.AcquireAsync("again", CancellationToken.None).WaitAsync(Soon);
    }

    [Fact]
    public async Task The_lease_is_released_when_its_holder_is_cancelled()
    {
        var lease = new SiteLease();
        using var cts = new CancellationTokenSource();
        var work = Task.Run(async () =>
        {
            await using var h = await lease.AcquireAsync("long", cts.Token);
            await Task.Delay(Timeout.Infinite, cts.Token);
        });
        while (lease.Holder == null) await Task.Delay(5);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        Assert.Null(lease.Holder);
    }

    [Fact]
    public void Registry_returns_the_same_lease_per_site()
    {
        var registry = new SiteLeaseRegistry();
        var a = Guid.NewGuid();
        Assert.Same(registry.Get(a), registry.Get(a));
        Assert.NotSame(registry.Get(a), registry.Get(Guid.NewGuid()));
    }

    [Fact]
    public async Task Someone_waiting_is_announced_so_a_caching_holder_can_let_go()
    {
        var lease = new SiteLease();
        var waits = 0;
        lease.Waiting += () => waits++;
        await using (var first = await lease.AcquireAsync("browsing", CancellationToken.None))
        {
            Assert.False(lease.HasWaiters);
            var second = lease.AcquireAsync("pushing a.pkg", CancellationToken.None);
            Assert.True(lease.HasWaiters);
            Assert.Equal(1, waits);
            await first.DisposeAsync();
            await using var h = await second;
            Assert.False(lease.HasWaiters);
        }
        await using (await lease.AcquireAsync("free", CancellationToken.None)) { }
        Assert.Equal(1, waits); // taking a free lease is not waiting
    }
}
