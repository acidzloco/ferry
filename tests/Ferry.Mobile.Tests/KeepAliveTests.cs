using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Mobile.Tests;

public class KeepAliveTests
{
    [Fact]
    public void Keep_alive_starts_updates_once_a_second_and_stops_ten_seconds_after_idle()
    {
        var platform = new FakeKeepAlive();
        var time = new FakeTimeProvider();
        var keep = new TransferKeepAlive(platform, time);
        keep.Update(0, 0, 0);
        Assert.Empty(platform.Calls);
        keep.Update(1, 25, 100);
        Assert.Equal(["start:Ferry · 1 transfer · 25 %"], platform.Calls);
        time.Advance(TimeSpan.FromMilliseconds(400));
        keep.Update(2, 50, 100); // within the second: not yet
        Assert.Single(platform.Calls);
        time.Advance(TimeSpan.FromMilliseconds(700));
        keep.Update(2, 60, 100);
        Assert.Equal("update:Ferry · 2 transfers · 60 %", platform.Calls[^1]);
        keep.Update(0, 100, 100);
        time.Advance(TimeSpan.FromSeconds(9));
        keep.Update(0, 100, 100);
        Assert.DoesNotContain("stop", platform.Calls);
        time.Advance(TimeSpan.FromSeconds(1.5));
        keep.Update(0, 100, 100);
        Assert.Equal("stop", platform.Calls[^1]);
        keep.Update(0, 100, 100);
        Assert.Single(platform.Calls, "stop");
    }

    [Fact]
    public void Work_returning_within_ten_seconds_keeps_the_service_running()
    {
        var platform = new FakeKeepAlive();
        var time = new FakeTimeProvider();
        var keep = new TransferKeepAlive(platform, time);
        keep.Update(1, 0, 10);
        keep.Update(0, 10, 10);
        time.Advance(TimeSpan.FromSeconds(6));
        keep.Update(1, 0, 10);
        time.Advance(TimeSpan.FromSeconds(6));
        keep.Update(1, 5, 10);
        Assert.DoesNotContain("stop", platform.Calls);
        Assert.Single(platform.Calls, c => c.StartsWith("start:"));
        Assert.Equal("update:Ferry · 1 transfer · 50 %", platform.Calls[^1]);
    }
}
