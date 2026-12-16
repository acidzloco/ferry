using Ferry.Core.Server;

namespace Ferry.Core.Tests;

public class PassivePortPoolTests
{
    [Fact]
    public void Rents_distinct_ports_until_exhausted_and_returns()
    {
        var pool = new PassivePortPool(50000, 50002);
        Assert.Equal(3, pool.Available);
        Assert.True(pool.TryRent(out var a));
        Assert.True(pool.TryRent(out var b));
        Assert.True(pool.TryRent(out var c));
        Assert.Equal(3, new[] { a, b, c }.Distinct().Count());
        Assert.All(new[] { a, b, c }, p => Assert.InRange(p, 50000, 50002));
        Assert.False(pool.TryRent(out _));
        Assert.Equal(0, pool.Available);
        pool.Return(b);
        Assert.Equal(1, pool.Available);
        Assert.True(pool.TryRent(out var d));
        Assert.Equal(b, d);
    }
}
