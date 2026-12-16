using System.Net;
using Ferry.Core.Server;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

public class LoginThrottleTests
{
    private static readonly IPAddress Ip = IPAddress.Parse("8.8.8.8");

    [Fact]
    public void Five_failures_block_then_window_expires()
    {
        var time = new FakeTimeProvider();
        var t = new LoginThrottle(time: time);
        for (var i = 0; i < 4; i++) t.RecordFailure(Ip);
        Assert.False(t.IsBlocked(Ip));
        t.RecordFailure(Ip);
        Assert.True(t.IsBlocked(Ip));
        time.Advance(TimeSpan.FromMinutes(6));
        Assert.False(t.IsBlocked(Ip));
    }

    [Fact]
    public void Success_clears_failures()
    {
        var t = new LoginThrottle(time: new FakeTimeProvider());
        for (var i = 0; i < 4; i++) t.RecordFailure(Ip);
        t.RecordSuccess(Ip);
        t.RecordFailure(Ip);
        Assert.False(t.IsBlocked(Ip));
    }

    [Fact]
    public void Other_ips_unaffected()
    {
        var t = new LoginThrottle(time: new FakeTimeProvider());
        for (var i = 0; i < 5; i++) t.RecordFailure(Ip);
        Assert.False(t.IsBlocked(IPAddress.Parse("1.1.1.1")));
    }
}
