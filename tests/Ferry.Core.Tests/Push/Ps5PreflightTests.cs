using Ferry.Core.Push;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Push;

public class Ps5PreflightTests
{
    [Fact]
    public async Task Online_when_the_greeting_arrives()
    {
        await using var fake = await Ps5Fake.StartAsync();
        Assert.Equal(PreflightResult.Online, await Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, TimeProvider.System, CancellationToken.None));
    }

    [Fact]
    public async Task Offline_when_refused()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.Offline = true;
        Assert.Equal(PreflightResult.Offline, await Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, TimeProvider.System, CancellationToken.None));
    }

    [Fact]
    public async Task NotAnswering_when_no_greeting_within_2_s()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.Silent = true;
        var clock = new FakeTimeProvider();
        var check = Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, clock, CancellationToken.None);
        await Task.Delay(300);
        Assert.False(check.IsCompleted, "waits for the greeting on the given clock");
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PreflightResult.NotAnswering, await check.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(2), Ps5Preflight.Timeout);
    }

    [Fact]
    public async Task Closes_its_connection_before_returning()
    {
        await using var fake = await Ps5Fake.StartAsync();
        await Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, TimeProvider.System, CancellationToken.None);
        Assert.Equal(0, fake.Current); // said goodbye (QUIT) before returning: the next connection is never a second one
        Assert.Equal(1, fake.Accepted);
        Assert.Equal(["QUIT"], fake.Commands);
    }
}
