using Ferry.Desktop;

namespace Ferry.App.Tests;

public class SingleInstanceTests
{
    private static string Suffix() => "-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Second_acquire_fails_while_first_alive()
    {
        var sfx = Suffix();
        using var first = SingleInstance.TryAcquire(sfx);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(sfx));
    }

    [Fact]
    public void Acquire_succeeds_after_first_disposed()
    {
        var sfx = Suffix();
        SingleInstance.TryAcquire(sfx)!.Dispose();
        using var again = SingleInstance.TryAcquire(sfx);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Signal_reaches_first_instance()
    {
        var sfx = Suffix();
        using var first = SingleInstance.TryAcquire(sfx)!;
        var got = new TaskCompletionSource();
        first.Activated += () => got.TrySetResult();
        Assert.True(SingleInstance.SignalExisting(sfx));
        await got.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        var again = new TaskCompletionSource(); // keeps listening after the first signal
        first.Activated += () => again.TrySetResult();
        Assert.True(SingleInstance.SignalExisting(sfx));
        await again.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Signal_without_instance_returns_false()
    {
        Assert.False(SingleInstance.SignalExisting(Suffix(), timeoutMs: 300));
    }

    [Fact]
    public void Names_are_per_user_and_session()
    {
        var (mutex, pipe) = SingleInstance.Names("");
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.StartsWith(@"Local\Ferry-", mutex);
        Assert.Contains(sid, mutex);
        Assert.Contains(sid, pipe);
        Assert.Contains($"-{System.Diagnostics.Process.GetCurrentProcess().SessionId}-", pipe);
    }
}
