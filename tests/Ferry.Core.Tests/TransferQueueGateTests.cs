using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

public class TransferQueueGateTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    /// <summary>Records the order of gate entry/exit and connection open/close.</summary>
    private sealed class Recorder
    {
        public readonly ConcurrentQueue<string> Log = new();
        public bool Available = true;
        public Exception? Refuse;
        public int Entered, Released;
        public int FailConnects; // the next N connects fail (the PS5 accepted TCP but never greeted, say)

        public ItemGate Gate => (item, ct) =>
        {
            if (Refuse != null) throw Refuse;
            Interlocked.Increment(ref Entered);
            Log.Enqueue("gate-in");
            return ValueTask.FromResult<IItemLease>(new Lease(this, item));
        };

        public Func<IRemoteFileSystem> Factory(MemoryServer server) => () =>
        {
            Log.Enqueue("open");
            return new Tracked(server.Connect(), () => Log.Enqueue("close"),
                () => Interlocked.Decrement(ref FailConnects) >= 0 ? new IOException("Timed out waiting for the greeting.") : null);
        };

        private sealed class Lease(Recorder r, TransferItem item) : IItemLease
        {
            public Task<string?> UnavailableReasonAsync(CancellationToken ct) => Task.FromResult(r.Available ? null : "PS5 offline");
            public ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref r.Released);
                r.Log.Enqueue($"gate-out:{item.State}");
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class Tracked(IRemoteFileSystem inner, Action onClose, Func<Exception?>? connectFails = null) : IRemoteFileSystem
    {
        private int _closed;
        public Task ConnectAsync(CancellationToken ct) => connectFails?.Invoke() is { } e ? Task.FromException(e) : inner.ConnectAsync(ct);
        public bool IsConnected => inner.IsConnected;
        public string? Fingerprint => inner.Fingerprint;
        public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct) => inner.ListAsync(path, ct);
        public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct) => inner.StatAsync(path, ct);
        public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => inner.OpenReadAsync(path, offset, ct);
        public Task<Stream> OpenWriteAsync(string path, long offset, CancellationToken ct) => inner.OpenWriteAsync(path, offset, ct);
        public Task CreateDirectoryAsync(string path, CancellationToken ct) => inner.CreateDirectoryAsync(path, ct);
        public Task RenameAsync(string from, string to, CancellationToken ct) => inner.RenameAsync(from, to, ct);
        public Task DeleteFileAsync(string path, CancellationToken ct) => inner.DeleteFileAsync(path, ct);
        public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct) => inner.DeleteDirectoryAsync(path, recursive, ct);
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) onClose();
            return inner.DisposeAsync();
        }
    }

    private static async Task DriveAsync(TransferQueue q, FakeTimeProvider time)
    {
        var sw = Stopwatch.StartNew();
        var idle = q.WhenIdleAsync(Ct);
        while (!idle.IsCompleted)
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("queue never went idle");
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(idle, Task.Delay(10));
        }
        await idle;
        await Task.Delay(50); // let the worker finish its item's cleanup after the state flip
    }

    private static string File(TempDir dir, string name, int size, out byte[] data)
    {
        data = RandomNumberGenerator.GetBytes(size);
        System.IO.File.WriteAllBytes(dir.Combine(name), data);
        return dir.Combine(name);
    }

    [Fact]
    public async Task Gate_is_held_for_the_whole_item_including_retries()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailWriteAfterBytesOnce = 600_000 };
        var rec = new Recorder();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        var item = q.EnqueueUpload(File(dir, "u.bin", 1_500_000, out var data), "/u.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(2, item.Attempts);
        Assert.Equal(data, server.Files["/u.bin"]);
        Assert.Equal(1, rec.Entered);
        Assert.Equal(1, rec.Released);
        Assert.Equal("gate-in", rec.Log.First());
        Assert.Equal("gate-out:Completed", rec.Log.Last());
    }

    [Fact]
    public async Task Connection_is_closed_before_the_gate_is_released()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var rec = new Recorder();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        q.EnqueueUpload(File(dir, "b.bin", 1000, out _), "/b.bin");
        await DriveAsync(q, time);
        Assert.Equal(["gate-in", "open", "close", "gate-out:Completed", "gate-in", "open", "close", "gate-out:Completed"], rec.Log.ToArray());
    }

    [Fact]
    public async Task A_connection_that_failed_to_connect_is_closed_too()
    {
        // A half-made connection left open would keep the PS5's only ftpsrv session busy.
        using var dir = new TempDir();
        var server = new MemoryServer();
        var rec = new Recorder { FailConnects = 1 };
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        await DriveAsync(q, time);
        Assert.Equal(["gate-in", "open", "close", "open", "close", "gate-out:Completed"], rec.Log.ToArray());
    }

    [Fact]
    public async Task Gate_refusal_pauses_without_using_an_attempt()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var rec = new Recorder { Refuse = new SiteUnavailableException("PS5 offline") };
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        var item = q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Paused, item.State);
        Assert.Equal("PS5 offline", item.Error);
        Assert.Equal(0, item.Attempts);
        Assert.DoesNotContain("open", rec.Log);
    }

    [Fact]
    public async Task Transient_failure_with_site_gone_pauses_without_counting()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailOpenWriteOnce = true };
        var rec = new Recorder { Available = false };
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        var item = q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Paused, item.State);
        Assert.Equal("PS5 offline", item.Error);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(1, rec.Released);
    }

    [Fact]
    public async Task Same_size_existing_target_is_marked_already_there()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = new byte[1000];
        server.Files["/b.bin"] = new byte[10];
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var same = q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin", i => i.SameSizeIsDone = true);
        var other = q.EnqueueUpload(File(dir, "b.bin", 1000, out _), "/b.bin", i => i.SameSizeIsDone = true);
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Skipped, same.State);
        Assert.True(same.AlreadyThere);
        Assert.Equal(new byte[1000], server.Files["/a.bin"]); // untouched
        Assert.Equal(TransferState.NeedsDecision, other.State); // a different size is never decided for the owner
        Assert.False(other.AlreadyThere);
    }

    [Fact]
    public async Task Read_back_verify_catches_a_corrupt_copy()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var corruptOnce = true;
        server.OnCommit = bytes =>
        {
            if (!corruptOnce || bytes.Length == 0) return bytes;
            corruptOnce = false;
            var copy = (byte[])bytes.Clone();
            copy[^1] ^= 0xFF;
            return copy;
        };
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var once = q.EnqueueUpload(File(dir, "a.bin", 5000, out var data), "/a.bin", i => i.VerifyReadBack = true);
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, once.State); // the bad copy was caught and sent again from 0
        Assert.Equal(2, once.Attempts);
        Assert.Equal(data, server.Files["/a.bin"]);

        server.OnCommit = bytes => { var c = (byte[])bytes.Clone(); if (c.Length > 0) c[0] ^= 1; return c; };
        var always = q.EnqueueUpload(File(dir, "b.bin", 5000, out _), "/b.bin", i => i.VerifyReadBack = true);
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Failed, always.State);
        Assert.Contains("Checksum mismatch", always.Error);
    }

    [Fact]
    public async Task Failure_holds_the_exception()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(new MemoryServer().Connect, 1, time: time);
        var item = q.EnqueueUpload(dir.Combine("missing.bin"), "/m.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.IsType<FileNotFoundException>(item.Failure);
    }

    [Fact]
    public async Task Events_report_the_first_write_and_the_settled_state()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(new MemoryServer().Connect, 1, time: time);
        var started = new ConcurrentQueue<Guid>();
        var settled = new ConcurrentQueue<(Guid, TransferState)>();
        q.TargetWriteStarted += i => started.Enqueue(i.Id);
        q.ItemSettled += i => settled.Enqueue((i.Id, i.State));
        var item = q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        await DriveAsync(q, time);
        Assert.Equal([item.Id], started.ToArray());
        Assert.Equal([(item.Id, TransferState.Completed)], settled.ToArray());
    }

    [Fact]
    public async Task Gate_is_released_when_the_item_is_cancelled_or_the_queue_is_disposed()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        var rec = new Recorder();
        var q = new TransferQueue(rec.Factory(server), 1, gate: rec.Gate);
        server.Files["/a.bin"] = new byte[4_000_000];
        server.Files["/b.bin"] = new byte[4_000_000];
        var a = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        while (a.State != TransferState.Running || a.TransferredBytes == 0) await Task.Delay(10);
        q.Cancel(a.Id);
        for (var i = 0; i < 200 && rec.Released < 1; i++) await Task.Delay(10);
        Assert.Equal(1, rec.Released);

        var b = q.EnqueueDownload("/b.bin", dir.Combine("b.bin"));
        while (b.State != TransferState.Running || b.TransferredBytes == 0) await Task.Delay(10);
        await q.DisposeAsync(); // Ferry closing mid-file
        Assert.Equal(2, rec.Released);
        Assert.Equal(TransferState.Paused, b.State);
        Assert.Equal(rec.Log.Count(l => l == "open"), rec.Log.Count(l => l == "close"));
    }

    [Fact]
    public async Task Ungated_queue_keeps_its_connection_between_items()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var rec = new Recorder();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time);
        q.EnqueueUpload(File(dir, "a.bin", 1000, out _), "/a.bin");
        q.EnqueueUpload(File(dir, "b.bin", 1000, out _), "/b.bin");
        await DriveAsync(q, time);
        Assert.Equal(1, rec.Log.Count(l => l == "open"));
    }

    [Fact]
    public async Task Unexpected_gate_error_fails_the_item_and_the_queue_keeps_working()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var rec = new Recorder { Refuse = new InvalidOperationException("gate bug") };
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(rec.Factory(server), 1, time: time, gate: rec.Gate);
        var a = q.EnqueueUpload(File(dir, "a.bin", 10, out _), "/a.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Failed, a.State);
        Assert.IsType<InvalidOperationException>(a.Failure);
        rec.Refuse = null;
        var b = q.EnqueueUpload(File(dir, "b.bin", 10, out _), "/b.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, b.State);
    }

    [Fact]
    public async Task Retry_and_forget_one_item()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var a = q.EnqueueUpload(dir.Combine("late.bin"), "/late.bin");
        var b = q.EnqueueUpload(dir.Combine("gone.bin"), "/gone.bin");
        await DriveAsync(q, time);
        Assert.Equal((TransferState.Failed, TransferState.Failed), (a.State, b.State));
        System.IO.File.WriteAllBytes(dir.Combine("late.bin"), new byte[10]);
        q.Retry(a.Id);
        q.Forget(b.Id);
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, a.State);
        Assert.DoesNotContain(b, q.Snapshot());
        q.Forget(a.Id);
        Assert.Empty(q.Snapshot());
    }
}
