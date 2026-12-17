using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Ferry.Desktop;

namespace Ferry.App.Tests;

public class McpPipeHostTests
{
    private static string UniqueName() => $"ferry-mcp-test-{Guid.NewGuid():N}";

    private static NamedPipeClientStream Client(string name) =>
        new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static bool CanConnect(string name, int ms)
    {
        using var c = Client(name);
        try { c.Connect(ms); return true; }
        catch (TimeoutException) { return false; }
    }

    [Fact]
    public async Task No_pipe_exists_before_start_or_after_stop()
    {
        var name = UniqueName();
        var host = new McpPipeHost((s, _, ct) => Task.Delay(Timeout.Infinite, ct), name);
        Assert.False(CanConnect(name, 200));
        host.Start();
        Assert.True(CanConnect(name, 2000));
        await host.StopAsync();
        Assert.False(CanConnect(name, 200));
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Reports_the_connecting_process_id()
    {
        var name = UniqueName();
        var pid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = new McpPipeHost((_, p, _) => { pid.TrySetResult(p); return Task.CompletedTask; }, name);
        host.Start();
        using var c = Client(name);
        await c.ConnectAsync(2000, TestContext.Current.CancellationToken);
        Assert.Equal(Environment.ProcessId, await pid.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Pipe_is_current_user_only()
    {
        var name = UniqueName();
        await using var host = new McpPipeHost((_, _, ct) => Task.Delay(Timeout.Infinite, ct), name);
        host.Start();
        using var c = Client(name);
        await c.ConnectAsync(2000, TestContext.Current.CancellationToken);
        var rules = c.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<AccessRule>()
            .Select(r => ((SecurityIdentifier)r.IdentityReference, r.AccessControlType)).ToList();
        var me = WindowsIdentity.GetCurrent().User!;
        Assert.Contains((me, AccessControlType.Allow), rules);
        foreach (var wide in new[] { WellKnownSidType.WorldSid, WellKnownSidType.BuiltinUsersSid, WellKnownSidType.AuthenticatedUserSid, WellKnownSidType.AnonymousSid })
            Assert.DoesNotContain(rules, r => r.Item1.IsWellKnown(wide) && r.AccessControlType == AccessControlType.Allow);
    }

    [Fact]
    public async Task Four_clients_at_once_fifth_waits()
    {
        var name = UniqueName();
        var release = new SemaphoreSlim(0);
        var serving = 0;
        await using var host = new McpPipeHost(async (_, _, ct) =>
        {
            Interlocked.Increment(ref serving);
            await release.WaitAsync(ct);
            Interlocked.Decrement(ref serving);
        }, name);
        host.Start();
        var clients = new List<NamedPipeClientStream>();
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var c = Client(name);
                clients.Add(c);
                await c.ConnectAsync(2000, TestContext.Current.CancellationToken);
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref serving) < 4 && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10, TestContext.Current.CancellationToken);
            var fifth = Client(name);
            clients.Add(fifth);
            Assert.Throws<TimeoutException>(() => fifth.Connect(300));
            release.Release();
            await fifth.ConnectAsync(5000, TestContext.Current.CancellationToken);
            Assert.True(fifth.IsConnected);
        }
        finally
        {
            release.Release(10);
            foreach (var c in clients) c.Dispose();
        }
    }
}
