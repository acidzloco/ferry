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

    private static IPAddress V4(int n) => new([(byte)(n >> 24 | 1), (byte)(n >> 16), (byte)(n >> 8), (byte)n]);

    [Fact]
    public void Addresses_whose_failures_expired_are_forgotten()
    {
        var time = new FakeTimeProvider();
        var t = new LoginThrottle(time: time);
        for (var i = 0; i < 1000; i++) t.RecordFailure(V4(i));
        Assert.Equal(1000, t.TrackedAddresses);
        time.Advance(TimeSpan.FromMinutes(6));
        t.RecordFailure(IPAddress.Parse("9.9.9.9"));
        Assert.Equal(1, t.TrackedAddresses);
    }

    [Fact]
    public void A_flood_from_many_addresses_cannot_grow_the_table_past_its_cap()
    {
        var t = new LoginThrottle(time: new FakeTimeProvider(), maxTracked: 100);
        for (var i = 0; i < 5000; i++) t.RecordFailure(V4(i));
        Assert.True(t.TrackedAddresses <= 100, $"{t.TrackedAddresses} tracked");
        for (var i = 0; i < 5; i++) t.RecordFailure(Ip); // the latest attacker is still caught
        Assert.True(t.IsBlocked(Ip));
    }

    [Fact]
    public void IPv6_addresses_in_one_64_block_share_a_counter()
    {
        // A home line gets a whole /64: rotating the low bits must not buy fresh attempts.
        var t = new LoginThrottle(time: new FakeTimeProvider());
        for (var i = 1; i <= 5; i++) t.RecordFailure(IPAddress.Parse($"2001:db8:1:2::{i:x}"));
        Assert.True(t.IsBlocked(IPAddress.Parse("2001:db8:1:2:ffff:ffff:ffff:ffff")));
        Assert.False(t.IsBlocked(IPAddress.Parse("2001:db8:1:3::1")));
        t.RecordSuccess(IPAddress.Parse("2001:db8:1:2::99"));
        Assert.False(t.IsBlocked(IPAddress.Parse("2001:db8:1:2::1")));
    }

    [Fact]
    public void IPv4_mapped_and_plain_IPv4_are_the_same_address()
    {
        var t = new LoginThrottle(time: new FakeTimeProvider());
        for (var i = 0; i < 5; i++) t.RecordFailure(IPAddress.Parse("::ffff:8.8.8.8"));
        Assert.True(t.IsBlocked(Ip));
    }

    [Fact]
    public void Failures_on_one_account_from_many_addresses_slow_that_account_down()
    {
        // One attacker with a /48 has 65,536 /64s: the per-address block alone doesn't slow them.
        var clock = new FakeTimeProvider();
        var t = new LoginThrottle(time: clock);
        for (var i = 0; i < 5; i++) t.RecordAccountFailure("ali");
        Assert.Equal(TimeSpan.Zero, t.AccountDelay("ali"));      // a few typos cost nothing
        t.RecordAccountFailure("ali");
        Assert.Equal(TimeSpan.FromSeconds(1), t.AccountDelay("ALI"));
        for (var i = 0; i < 10; i++) t.RecordAccountFailure("ali");
        Assert.Equal(LoginThrottle.MaxAccountDelay, t.AccountDelay("ali")); // capped: slowed, never locked out
        Assert.Equal(TimeSpan.Zero, t.AccountDelay("abu"));      // other accounts unaffected
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(TimeSpan.Zero, t.AccountDelay("ali"));      // forgotten after the window
    }
}
