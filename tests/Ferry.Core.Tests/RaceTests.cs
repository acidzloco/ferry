using Ferry.Core.Remote;

namespace Ferry.Core.Tests;

public class RaceTests
{
    private static CancellationToken Ct => CancellationToken.None;
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(30);

    private sealed class Prize(string name) : IDisposable
    {
        public string Name => name;
        public readonly TaskCompletionSource Gone = new();
        public void Dispose() => Gone.TrySetResult();
    }

    private static async Task<Prize> Never(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return null!; }

    [Fact]
    public async Task The_first_way_wins_when_it_answers_in_time()
    {
        var second = 0;
        var p = await Race.FirstAsync<Prize>([_ => Task.FromResult(new Prize("a")), _ => { second++; return Task.FromResult(new Prize("b")); }], Ct, TimeSpan.FromSeconds(5));
        Assert.Equal(("a", 0), (p.Name, second));
    }

    [Fact]
    public async Task A_silent_or_failed_way_lets_the_next_start()
    {
        Assert.Equal("b", (await Race.FirstAsync<Prize>([Never, _ => Task.FromResult(new Prize("b"))], Ct, Short)).Name);
        Assert.Equal("b", (await Race.FirstAsync<Prize>([_ => Task.FromException<Prize>(new IOException()), _ => Task.FromResult(new Prize("b"))], Ct, TimeSpan.FromHours(1))).Name);
    }

    [Fact]
    public async Task A_late_loser_is_disposed()
    {
        var late = new Prize("late");
        var release = new TaskCompletionSource<Prize>();
        await Race.FirstAsync<Prize>([_ => release.Task, _ => Task.FromResult(new Prize("b"))], Ct, Short);
        Assert.False(late.Gone.Task.IsCompleted);
        release.SetResult(late);
        await late.Gone.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task All_failing_reports_every_reason_and_none_is_an_error_too()
    {
        var e = await Assert.ThrowsAsync<AggregateException>(() => Race.FirstAsync<Prize>([_ => Task.FromException<Prize>(new IOException("1")), _ => Task.FromException<Prize>(new IOException("2"))], Ct, Short));
        Assert.Equal(["1", "2"], e.InnerExceptions.Select(x => x.Message));
        await Assert.ThrowsAsync<AggregateException>(() => Race.FirstAsync<Prize>([], Ct));
    }

    [Fact]
    public async Task Cancelling_stops_it()
    {
        using var stop = new CancellationTokenSource(Short);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Race.FirstAsync<Prize>([Never], stop.Token));
    }
}
