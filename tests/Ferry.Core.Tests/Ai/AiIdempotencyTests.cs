using Ferry.Core.Ai;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Ai;

public class AiIdempotencyTests
{
    private static readonly AiWriteResult Queued = new("queued", [Guid.NewGuid()]);

    [Fact]
    public async Task Same_key_and_id_runs_once_and_returns_the_first_result()
    {
        var idem = new AiIdempotency(new FakeTimeProvider());
        var runs = 0;
        var repeats = 0;
        Task<AiWriteResult> Work() { runs++; return Task.FromResult(Queued); }
        var a = await idem.RunAsync("k", "r1", Work, () => repeats++);
        var b = await idem.RunAsync("k", "r1", Work, () => repeats++);
        Assert.Equal(1, runs);
        Assert.Same(a, b);
        Assert.Equal(1, repeats);
    }

    [Fact]
    public async Task Without_an_id_every_call_runs_and_other_clients_are_separate()
    {
        var idem = new AiIdempotency(new FakeTimeProvider());
        var runs = 0;
        Task<AiWriteResult> Work() { runs++; return Task.FromResult(Queued); }
        await idem.RunAsync("k", null, Work);
        await idem.RunAsync("k", null, Work);
        await idem.RunAsync("k", "r", Work);
        await idem.RunAsync("other", "r", Work);
        Assert.Equal(4, runs);
    }

    [Fact]
    public async Task A_repeat_while_running_is_pending_and_does_not_run_again()
    {
        var idem = new AiIdempotency(new FakeTimeProvider());
        var popup = new TaskCompletionSource<AiWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        var first = idem.RunAsync("k", "r", () => { runs++; return popup.Task; });
        var again = await idem.RunAsync("k", "r", () => { runs++; return popup.Task; });
        Assert.Equal("pending", again.Outcome);
        Assert.Empty(again.TransferIds);
        popup.SetResult(Queued);
        Assert.Same(Queued, await first);
        Assert.Same(Queued, await idem.RunAsync("k", "r", () => { runs++; return popup.Task; }));
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_denied_request_stays_denied()
    {
        var idem = new AiIdempotency(new FakeTimeProvider());
        var runs = 0;
        Task<AiWriteResult> Deny() { runs++; throw new AiRefusedException(AiText.Denied); }
        await Assert.ThrowsAsync<AiRefusedException>(() => idem.RunAsync("k", "r", Deny));
        var e = await Assert.ThrowsAsync<AiRefusedException>(() => idem.RunAsync("k", "r", Deny));
        Assert.Equal(AiText.Denied, e.Message);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_cancelled_call_is_not_remembered()
    {
        var idem = new AiIdempotency(new FakeTimeProvider());
        var runs = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => idem.RunAsync("k", "r", () => { runs++; throw new OperationCanceledException(); }));
        await idem.RunAsync("k", "r", () => { runs++; return Task.FromResult(Queued); });
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Ids_expire_after_10_minutes()
    {
        var time = new FakeTimeProvider();
        var idem = new AiIdempotency(time);
        var runs = 0;
        Task<AiWriteResult> Work() { runs++; return Task.FromResult(Queued); }
        await idem.RunAsync("k", "r", Work);
        time.Advance(AiIdempotency.Window - TimeSpan.FromSeconds(1));
        await idem.RunAsync("k", "r", Work);
        Assert.Equal(1, runs);
        time.Advance(TimeSpan.FromSeconds(1));
        await idem.RunAsync("k", "r", Work);
        Assert.Equal(2, runs);
    }
}
