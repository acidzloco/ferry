using System.Net;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

public class AccountThrottleServerTests
{
    [Fact]
    public async Task After_failures_from_many_addresses_even_a_good_login_waits_for_the_delay()
    {
        var clock = new FakeTimeProvider();
        await using var s = await TestServer.StartAsync(o => o.Time = clock);
        for (var i = 2; i <= 7; i++) // six failures, each from a different address: no address is blocked
        {
            using var c = await RawFtp.ConnectFromAsync(IPAddress.Parse($"127.0.0.{i}"), s.Port);
            Assert.StartsWith("530", await c.LoginAsync(pass: "salah"));
        }
        using var owner = await RawFtp.ConnectFromAsync(IPAddress.Parse("127.0.0.9"), s.Port);
        await owner.SendAsync("USER " + TestServer.User);
        var reply = owner.SendAsync("PASS " + TestServer.Pass);
        await Task.Delay(300);
        Assert.False(reply.IsCompleted, "the account is being slowed down");
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.StartsWith("230", await reply.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
