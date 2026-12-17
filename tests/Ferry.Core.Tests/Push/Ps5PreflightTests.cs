using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Ferry.Core.Push;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Push;

[CollectionDefinition(nameof(UnobservedTasks), DisableParallelization = true)]
public sealed class UnobservedTasks;

[Collection(nameof(UnobservedTasks))] // watches a process-wide event: runs alone
public class Ps5PreflightTests
{
    /// <summary>This PC's connections to the fake that are still open or still being made.</summary>
    private static int OpenTo(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
        .Count(c => c.RemoteEndPoint.Port == port && IPAddress.IsLoopback(c.RemoteEndPoint.Address)
            && c.State is TcpState.Established or TcpState.SynSent);

    [Fact]
    public async Task A_connect_cut_by_the_deadline_leaves_no_failed_task_behind()
    {
        // Live: PS5 off → each 2 s check abandoned its connect, which failed later unobserved ("Background task error
        // SocketException 995"). On Windows a refused localhost connect is retried for ~2 s, so the fake's refused port
        // is still connecting when the fake clock's deadline hits.
        await using var fake = await Ps5Fake.StartAsync();
        fake.Offline = true;
        var errors = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => x is SocketException)) errors.Enqueue(e.Exception);
        }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var clock = new FakeTimeProvider();
            for (var i = 0; i < 4; i++)
            {
                var check = Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, clock, CancellationToken.None);
                clock.Advance(Ps5Preflight.Timeout);
                Assert.Equal(PreflightResult.Offline, await check.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal(0, OpenTo(fake.Port));
            }
            await Task.Delay(3000); // let any cut connect finish failing
            for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            Assert.Empty(errors);
        }
        finally { TaskScheduler.UnobservedTaskException -= OnUnobserved; }
    }

    [Fact]
    public async Task No_greeting_closes_its_connection_before_returning()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.Silent = true;
        var clock = new FakeTimeProvider();
        var check = Ps5Preflight.CheckAsync("127.0.0.1", fake.Port, clock, CancellationToken.None);
        while (fake.Accepted == 0) await Task.Delay(10);
        clock.Advance(Ps5Preflight.Timeout);
        Assert.Equal(PreflightResult.NotAnswering, await check.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, OpenTo(fake.Port)); // nothing left that ftpsrv would later serve and wait on
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (fake.Current != 0 && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
        Assert.Equal(0, fake.Current);
    }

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
