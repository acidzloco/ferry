using System.Collections.Concurrent;
using System.Diagnostics;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

/// <summary>The queue's Logbook report: what moved, how much, which way and how it ended — reports only.</summary>
public class TransferReportTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static async Task UntilAsync(Func<bool> done, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    /// <summary>Advances fake time (for retry backoff) until the queue is idle.</summary>
    private static async Task DriveAsync(TransferQueue q, FakeTimeProvider time, int maxSeconds = 60)
    {
        var sw = Stopwatch.StartNew();
        var idle = q.WhenIdleAsync(Ct);
        while (!idle.IsCompleted)
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(maxSeconds)) throw new TimeoutException("queue never went idle");
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(idle, Task.Delay(10));
        }
        await idle;
    }

    [Fact]
    public async Task A_finished_upload_and_download_are_reported_with_bytes_and_direction()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/back.bin"] = new byte[3000];
        var local = dir.Combine("up.bin");
        File.WriteAllBytes(local, new byte[1200]);
        var reports = new ConcurrentQueue<TransferReport>();
        await using var q = new TransferQueue(server.Connect, 1);
        q.TransferDone += reports.Enqueue;

        q.EnqueueUpload(local, "/up.bin");
        await q.WhenIdleAsync(Ct);
        q.EnqueueDownload("/back.bin", dir.Combine("back.bin"));
        await q.WhenIdleAsync(Ct);

        await UntilAsync(() => reports.Count == 2);
        var list = reports.ToList();
        var up = list.Single(r => r.Direction == TransferDirection.Upload);
        Assert.Equal("up.bin", up.Name);
        Assert.Equal(1200, up.Bytes);
        Assert.Equal(TransferState.Completed, up.State);
        var down = list.Single(r => r.Direction == TransferDirection.Download);
        Assert.Equal("back.bin", down.Name);
        Assert.Equal(3000, down.Bytes);
        Assert.Equal(TransferState.Completed, down.State);
    }

    [Fact]
    public async Task A_failed_file_is_reported_as_failed()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailEveryRead = 99 }; // the remote refuses every read
        server.Files["/lost.bin"] = new byte[10];
        var time = new FakeTimeProvider();
        var reports = new ConcurrentQueue<TransferReport>();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        q.TransferDone += reports.Enqueue;
        q.EnqueueDownload("/lost.bin", dir.Combine("out.bin"));
        await DriveAsync(q, time);

        await UntilAsync(() => !reports.IsEmpty);
        var r = Assert.Single(reports);
        Assert.Equal(TransferState.Failed, r.State);
        Assert.Equal("lost.bin", r.Name);
    }

    [Fact]
    public async Task A_throwing_listener_does_not_break_the_queue()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = new byte[100];
        server.Files["/b.bin"] = new byte[100];
        await using var q = new TransferQueue(server.Connect, 1);
        q.TransferDone += _ => throw new InvalidOperationException("boom");
        q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        q.EnqueueDownload("/b.bin", dir.Combine("b.bin"));
        await q.WhenIdleAsync(Ct);
        await UntilAsync(() => File.Exists(dir.Combine("b.bin")) && File.Exists(dir.Combine("a.bin")));
        Assert.Equal(100, new FileInfo(dir.Combine("b.bin")).Length);
    }
}
