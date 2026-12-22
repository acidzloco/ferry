using System.Diagnostics;
using Ferry.Core.Ai;
using Ferry.Core.Transfer;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

public class TransferQueueLockTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Site = Guid.NewGuid();

    private static async Task WaitUntilAsync(Func<bool> cond, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(5); }
    }

    private static TransferQueue Queue(MemoryServer server, DestinationLocks locks, TimeProvider? time = null) =>
        new(server.Connect, 1, ConflictAction.Ask, time, locks: locks,
            keyOf: i => i.Direction == TransferDirection.Upload ? DestinationKey.Remote(Site, i.RemotePath) : DestinationKey.Local(i.LocalPath),
            owner: new DestinationHolder("you", () => { }));

    [Fact]
    public async Task An_owner_item_waits_while_an_ai_holds_the_target_then_runs()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        var locks = new DestinationLocks();
        var ai = locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), new DestinationHolder("Claude", () => { }))!;
        await using var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.WaitingFor == "waiting: Claude is writing this");
        Assert.False(server.Files.ContainsKey("/x.bin"));
        ai.Dispose();
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Null(item.WaitingFor);
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin"))); // released when settled
    }

    [Fact]
    public async Task Cancel_through_the_holder_frees_the_owner_item()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        var locks = new DestinationLocks();
        DestinationLock? ai = null;
        ai = locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), new DestinationHolder("Claude", () => ai!.Dispose()))!;
        await using var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.WaitingFor != null);
        locks.HolderOf(DestinationKey.Remote(Site, "/x.bin"))!.Cancel();
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
    }

    [Fact]
    public async Task Rename_on_conflict_moves_the_lock()
    {
        using var dir = new TempDir();
        var target = dir.Combine("x.bin");
        File.WriteAllText(target, "already here");
        var server = new MemoryServer { Gate = new SemaphoreSlim(0) };
        server.Files["/x.bin"] = new byte[200_000];
        var locks = new DestinationLocks();
        await using var q = Queue(server, locks);
        var item = q.EnqueueDownload("/x.bin", target, i => i.Conflict = ConflictAction.Rename);
        await WaitUntilAsync(() => item.LocalPath != target && item.State == TransferState.Running);
        Assert.NotNull(locks.HolderOf(DestinationKey.Local(item.LocalPath)));
        Assert.Null(locks.HolderOf(DestinationKey.Local(target)));
        server.Gate.Release(100_000);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal("already here", File.ReadAllText(target));
    }

    [Fact]
    public async Task Needs_decision_keeps_the_lock_until_skip()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        server.Files["/x.bin"] = [9];
        var locks = new DestinationLocks();
        await using var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        Assert.NotNull(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
        q.Resolve(item.Id, ConflictAction.Skip);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Skipped, item.State);
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
    }

    [Fact]
    public async Task Cancelling_a_waiting_decision_releases_the_lock()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        server.Files["/x.bin"] = [9];
        var locks = new DestinationLocks();
        await using var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        q.Cancel(item.Id);
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
    }

    [Fact]
    public async Task Disposing_a_queue_mid_transfer_frees_the_target()
    {
        // Browse reconnects (or Push is rebuilt after a site edit) while an item runs: the next writer must not wait forever.
        using var dir = new TempDir();
        var server = new MemoryServer { Gate = new SemaphoreSlim(0) };
        server.Files["/big.iso"] = new byte[200_000];
        var locks = new DestinationLocks();
        var q = Queue(server, locks);
        var item = q.EnqueueDownload("/big.iso", dir.Combine("big.iso"));
        await WaitUntilAsync(() => item.State == TransferState.Running && item.Lock != null);
        await q.DisposeAsync();
        Assert.Equal(TransferState.Paused, item.State);
        Assert.Null(locks.HolderOf(DestinationKey.Local(dir.Combine("big.iso"))));
    }

    [Fact]
    public async Task Disposing_a_queue_frees_a_target_waiting_on_overwrite_or_skip()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        server.Files["/x.bin"] = [9];
        var locks = new DestinationLocks();
        var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        await q.DisposeAsync();
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
    }

    [Fact]
    public async Task Forgetting_a_waiting_decision_frees_the_target()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        server.Files["/x.bin"] = [9];
        var locks = new DestinationLocks();
        await using var q = Queue(server, locks);
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        q.Forget(item.Id);
        Assert.Null(locks.HolderOf(DestinationKey.Remote(Site, "/x.bin")));
        Assert.Null(item.WaitingFor);
    }

    private sealed class OneSiteGate
    {
        public int Held;
        public ItemGate Gate => (_, _) => { Interlocked.Increment(ref Held); return ValueTask.FromResult<IItemLease>(new Lease(this)); };
        private sealed class Lease(OneSiteGate g) : IItemLease
        {
            public Task<string?> UnavailableReasonAsync(CancellationToken ct) => Task.FromResult<string?>(null);
            public ValueTask DisposeAsync() { Interlocked.Decrement(ref g.Held); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public async Task An_item_waiting_for_a_target_doesnt_hold_the_site()
    {
        // On a PS5 the AI holding the target needs the same one connection to finish: waiting with it would deadlock.
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("x.bin"), "data");
        var server = new MemoryServer();
        var locks = new DestinationLocks();
        var ai = locks.TryTake(DestinationKey.Remote(Site, "/x.bin"), new DestinationHolder("Claude", () => { }))!;
        var gate = new OneSiteGate();
        await using var q = new TransferQueue(server.Connect, 1, ConflictAction.Ask, gate: gate.Gate, locks: locks,
            keyOf: i => DestinationKey.Remote(Site, i.RemotePath), owner: new DestinationHolder("you", () => { }));
        var item = q.EnqueueUpload(dir.Combine("x.bin"), "/x.bin");
        await WaitUntilAsync(() => item.WaitingFor != null);
        Assert.Equal(0, gate.Held);
        ai.Dispose();
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(0, gate.Held);
    }

    [Fact]
    public async Task Pause_then_resume_of_a_queued_item_with_two_connections_starts_the_file_once()
    {
        // Pausing a queued item and resuming it writes a second copy into the workers' channel; with two workers
        // both copies could start the same file (the old deferred finding).
        using var dir = new TempDir();
        var server = new MemoryServer { Gate = new SemaphoreSlim(0) };
        server.Files["/a.bin"] = new byte[1000];
        server.Files["/b.bin"] = new byte[1000];
        server.Files["/x.bin"] = [1, 2, 3, 4, 5];
        var locks = new DestinationLocks();
        var held = locks.TryTake(DestinationKey.Local(dir.Combine("x.bin")), new DestinationHolder("Claude", () => { }))!;
        await using var q = new TransferQueue(server.Connect, 2, ConflictAction.Ask, locks: locks,
            keyOf: i => DestinationKey.Local(i.LocalPath), owner: new DestinationHolder("you", () => { }));
        var a = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        var b = q.EnqueueDownload("/b.bin", dir.Combine("b.bin"));
        await WaitUntilAsync(() => a.State == TransferState.Running && b.State == TransferState.Running); // both workers busy
        var x = q.EnqueueDownload("/x.bin", dir.Combine("x.bin"));
        await Task.Delay(50);
        Assert.Equal(TransferState.Queued, x.State);

        q.Pause(x.Id);  // still queued: no worker has it yet
        Assert.Equal(TransferState.Paused, x.State);
        q.Resume(x.Id); // a second channel entry for the same item
        Assert.Equal(TransferState.Queued, x.State);

        server.Gate.Release(100);
        await WaitUntilAsync(() => x.WaitingFor != null); // a worker is on it, waiting for Claude's lock
        held.Dispose();
        await q.WhenIdleAsync(Ct);

        Assert.Equal(TransferState.Completed, x.State);
        Assert.Equal(3, server.ReadOffsets.Count(o => o == 0)); // a, b and x once each — x not twice
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(dir.Combine("x.bin")));
    }

    [Fact]
    public async Task Approved_upload_whose_source_changed_fails_and_sends_nothing()
    {
        using var dir = new TempDir();
        var path = dir.Combine("x.bin");
        File.WriteAllText(path, "approved");
        var info = new FileInfo(path);
        var snapshot = new ApprovedSnapshot(info.Length, new DateTimeOffset(info.LastWriteTimeUtc));
        File.WriteAllText(path, "something else entirely");
        var server = new MemoryServer();
        await using var q = Queue(server, new DestinationLocks());
        var item = q.EnqueueUpload(path, "/x.bin", i => i.Approved = snapshot);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal(AiText.Changed, item.Error);
        Assert.False(server.Files.ContainsKey("/x.bin"));
        Assert.Equal(1, item.Attempts); // no retries
    }

    [Fact]
    public async Task Approved_upload_whose_time_changed_with_the_same_size_fails()
    {
        using var dir = new TempDir();
        var path = dir.Combine("x.bin");
        File.WriteAllText(path, "aaaa");
        var info = new FileInfo(path);
        var snapshot = new ApprovedSnapshot(info.Length, new DateTimeOffset(info.LastWriteTimeUtc));
        File.WriteAllText(path, "bbbb");
        File.SetLastWriteTimeUtc(path, info.LastWriteTimeUtc.AddMinutes(1));
        var server = new MemoryServer();
        await using var q = Queue(server, new DestinationLocks());
        var item = q.EnqueueUpload(path, "/x.bin", i => i.Approved = snapshot);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(AiText.Changed, item.Error);
        Assert.False(server.Files.ContainsKey("/x.bin"));
    }

    [Fact]
    public async Task Approved_download_whose_remote_changed_fails()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/x.bin"] = [1, 2, 3];
        var snapshot = new ApprovedSnapshot(3, null);
        server.Files["/x.bin"] = [1, 2, 3, 4, 5];
        await using var q = Queue(server, new DestinationLocks());
        var item = q.EnqueueDownload("/x.bin", dir.Combine("x.bin"), i => i.Approved = snapshot);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal(AiText.Changed, item.Error);
        Assert.False(File.Exists(dir.Combine("x.bin")));
        Assert.False(File.Exists(dir.Combine("x.bin" + TransferQueue.PartSuffix)));
    }

    [Fact]
    public async Task A_resume_after_the_source_changed_fails_instead_of_appending()
    {
        using var dir = new TempDir();
        var path = dir.Combine("x.bin");
        File.WriteAllBytes(path, new byte[300_000]);
        var info = new FileInfo(path);
        var snapshot = new ApprovedSnapshot(info.Length, new DateTimeOffset(info.LastWriteTimeUtc));
        var server = new MemoryServer { FailWriteAfterBytesOnce = 100_000 };
        var time = new FakeTimeProvider();
        await using var q = Queue(server, new DestinationLocks(), time);
        var item = q.EnqueueUpload(path, "/x.bin", i => i.Approved = snapshot);
        await WaitUntilAsync(() => item.Error?.StartsWith("Retrying", StringComparison.Ordinal) == true);
        File.SetLastWriteTimeUtc(path, info.LastWriteTimeUtc.AddMinutes(5)); // edited between attempts
        var idle = q.WhenIdleAsync(Ct);
        while (!idle.IsCompleted) { time.Advance(TimeSpan.FromSeconds(1)); await Task.WhenAny(idle, Task.Delay(10)); }
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal(AiText.Changed, item.Error);
    }
}
