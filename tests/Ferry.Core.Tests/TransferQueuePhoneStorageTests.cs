using System.Diagnostics;
using System.Security.Cryptography;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

/// <summary>The queue on phone storage (a SAF folder): a provider that can't resume makes the item start over from 0.</summary>
public class TransferQueuePhoneStorageTests
{
    private const string Root = "saf:k1";
    private readonly FakeSafDocuments _docs = new();
    private SafFileSystem Phone() => new(Root, FakeSafDocuments.Tree, _docs, "Download");

    private static async Task DriveAsync(TransferQueue q, FakeTimeProvider time, int maxSeconds = 60)
    {
        var sw = Stopwatch.StartNew();
        var idle = q.WhenIdleAsync(CancellationToken.None);
        while (!idle.IsCompleted)
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(maxSeconds)) throw new TimeoutException("queue never went idle");
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(idle, Task.Delay(10));
        }
        await idle;
    }

    private void PutPart(string name, byte[] bytes)
    {
        using var w = Phone().OpenWrite($"{Root}/{name}", FsWriteMode.Truncate);
        w.Write(bytes);
    }

    [Fact]
    public async Task A_download_into_a_folder_without_rw_resume_restarts_from_zero_and_completes()
    {
        var data = RandomNumberGenerator.GetBytes(1000);
        var server = new MemoryServer();
        server.Files["/f.bin"] = data;
        PutPart("f.bin.ferrypart", data[..400]);
        _docs.NoReadWrite = true;
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time, local: Phone());
        var item = q.EnqueueDownload("/f.bin", $"{Root}/f.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, _docs.Bytes("f.bin"));
        Assert.Equal(["f.bin"], _docs.Names());
    }

    [Fact]
    public async Task An_upload_from_a_source_that_cannot_seek_restarts_from_zero_and_completes()
    {
        var data = RandomNumberGenerator.GetBytes(1000);
        PutPart("f.bin", data);
        _docs.NoSeek = true;
        var server = new MemoryServer { FailWriteAfterBytesOnce = 400 }; // the first attempt leaves 400 bytes on the server
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time, local: Phone());
        var item = q.EnqueueUpload($"{Root}/f.bin", "/f.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, server.Files["/f.bin"]);
    }

    [Fact]
    public async Task A_ferrypart_left_by_a_killed_app_is_resumed_when_the_folder_allows_rw()
    {
        var data = RandomNumberGenerator.GetBytes(1000);
        var server = new MemoryServer();
        server.Files["/f.bin"] = data;
        PutPart("f.bin.ferrypart", data[..400]);
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time, local: Phone());
        var item = q.EnqueueDownload("/f.bin", $"{Root}/f.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, _docs.Bytes("f.bin"));
        Assert.Equal([400L], server.ReadOffsets.ToArray());
        Assert.Equal(1, item.Attempts);
    }

    [Fact]
    public async Task A_restart_happens_once_per_attempt_not_in_a_loop()
    {
        var data = RandomNumberGenerator.GetBytes(1000);
        var server = new MemoryServer();
        server.Files["/f.bin"] = data;
        PutPart("f.bin.ferrypart", data[..400]);
        _docs.NoReadWrite = true;
        _docs.NoSeek = true;
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time, local: Phone());
        var item = q.EnqueueDownload("/f.bin", $"{Root}/f.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(2, item.Attempts);
        Assert.Equal([0L], server.ReadOffsets.ToArray());
    }
}
