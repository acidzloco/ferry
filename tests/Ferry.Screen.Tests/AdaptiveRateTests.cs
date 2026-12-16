using Ferry.Screen.Host;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

public class AdaptiveRateTests
{
    private static readonly TimeSpan Good = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void Starts_at_max_and_steps_down_a_quarter_on_a_drop()
    {
        var r = new AdaptiveRate(1_000_000, 4_000_000, new FakeTimeProvider());
        Assert.Equal(4_000_000, r.Current);
        Assert.Equal(3_000_000, r.OnSample(Good, dropped: true));
    }

    [Fact]
    public void Steps_down_at_most_once_a_second()
    {
        var time = new FakeTimeProvider();
        var r = new AdaptiveRate(1_000_000, 4_000_000, time);
        r.OnSample(Good, false); // the link's own round trip
        r.OnSample(Good, true);
        Assert.Equal(3_000_000, r.OnSample(TimeSpan.FromSeconds(2), true));
        time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Equal(2_250_000, r.OnSample(TimeSpan.FromMilliseconds(600), false)); // high lag counts too
    }

    [Fact]
    public void Never_below_min()
    {
        var time = new FakeTimeProvider();
        var r = new AdaptiveRate(1_000_000, 4_000_000, time);
        for (var i = 0; i < 20; i++) { r.OnSample(Good, true); time.Advance(TimeSpan.FromSeconds(2)); }
        Assert.Equal(1_000_000, r.Current);
    }

    [Fact]
    public void Steps_up_after_five_good_seconds_and_never_above_max()
    {
        var time = new FakeTimeProvider();
        var r = new AdaptiveRate(1_000_000, 4_000_000, time);
        r.OnSample(Good, true); // 3.0 M
        for (var i = 0; i < 4; i++) { time.Advance(TimeSpan.FromSeconds(1)); r.OnSample(Good, false); }
        Assert.Equal(3_000_000, r.Current); // only 4 s
        time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Equal(3_300_000, r.OnSample(Good, false));
        for (var i = 0; i < 40; i++) { time.Advance(TimeSpan.FromSeconds(1)); r.OnSample(Good, false); }
        Assert.Equal(4_000_000, r.Current);
    }

    [Fact]
    public void Middling_lag_neither_raises_nor_lowers()
    {
        var time = new FakeTimeProvider();
        var r = new AdaptiveRate(1_000_000, 4_000_000, time);
        r.OnSample(Good, false); // the link's own round trip
        r.OnSample(Good, true);
        for (var i = 0; i < 10; i++) { time.Advance(TimeSpan.FromSeconds(1)); r.OnSample(TimeSpan.FromMilliseconds(300), false); }
        Assert.Equal(3_000_000, r.Current);
    }

    [Fact]
    public void A_steady_long_round_trip_is_not_congestion_so_the_rate_recovers()
    {
        var time = new FakeTimeProvider();
        var r = new AdaptiveRate(1_000_000, 4_000_000, time);
        var rtt = TimeSpan.FromMilliseconds(200); // Tailscale over mobile data: slow but steady
        r.OnSample(rtt, false);
        r.OnSample(rtt, true); // one hiccup: 3.0 M
        for (var i = 0; i < 6; i++) { time.Advance(TimeSpan.FromSeconds(1)); r.OnSample(rtt, false); }
        Assert.Equal(3_300_000, r.Current);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2_475_000, r.OnSample(rtt + TimeSpan.FromMilliseconds(600), false)); // queueing on top of it still counts
    }
}
