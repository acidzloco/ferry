using Ferry.Core.Storage;
using System.Diagnostics;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Transfer;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

public class TransferQueueTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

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

    private static async Task WaitUntilAsync(Func<bool> cond, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(5); }
    }

    [Fact]
    public async Task Upload_and_download_roundtrip_against_real_server()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        var local = s.Data.Combine("five.bin");
        File.WriteAllBytes(local, data);
        var profile = new ConnectionProfile("127.0.0.1", s.Port, Protocol.Ftp, TestServer.User, TestServer.Pass);
        await using var q = new TransferQueue(() => RemoteFactory.Create(profile, new FakeTrust(true)), 2);

        var up = q.EnqueueUpload(local, "/five.bin");
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, up.State);
        Assert.Equal(data, File.ReadAllBytes(s.Root.Combine("five.bin")));
        Assert.Equal(data.Length, up.TransferredBytes);

        var back = s.Data.Combine("back.bin");
        var down = q.EnqueueDownload("/five.bin", back);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, down.State);
        Assert.Equal(data, File.ReadAllBytes(back));
        Assert.False(File.Exists(back + ".ferrypart"));
    }

    [Fact]
    public async Task Drop_mid_transfer_resumes_without_duplicates()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024);
        server.Files["/big.bin"] = data;
        server.FailReadAfterBytesOnce = 2 * 1024 * 1024;
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var item = q.EnqueueDownload("/big.bin", dir.Combine("big.bin"));
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(2, item.Attempts);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("big.bin")));
        Assert.Equal([0L, 2L * 1024 * 1024], server.ReadOffsets.ToArray());
    }

    [Fact]
    public async Task Large_offset_resume()
    {
        using var dir = new TempDir();
        var target = dir.Combine("game.pkg");
        var part = target + ".ferrypart";
        const long fiveGb = 5L * 1024 * 1024 * 1024;
        const long partSize = 4_831_838_208; // 4.5 GiB
        File.WriteAllBytes(part, []);
        using (var p = Process.Start(new ProcessStartInfo("fsutil", $"sparse setflag \"{part}\"") { CreateNoWindow = true, UseShellExecute = false })!) p.WaitForExit();
        using (var fs = new FileStream(part, FileMode.Open)) fs.SetLength(partSize);

        var server = new MemoryServer();
        server.Files["/game.pkg"] = [];
        server.FakeSizes["/game.pkg"] = fiveGb;
        server.FailEveryRead = 1000;
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var item = q.EnqueueDownload("/game.pkg", target);
        await WaitUntilAsync(() => !server.ReadOffsets.IsEmpty);
        q.Cancel(item.Id);
        Assert.Equal(partSize, server.ReadOffsets.First());
        Assert.Equal(fiveGb, item.TotalBytes);
    }

    [Fact]
    public async Task Pause_then_resume_completes()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { ChunkDelay = TimeSpan.FromMilliseconds(5) };
        var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        server.Files["/p.bin"] = data;
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueDownload("/p.bin", dir.Combine("p.bin"));
        await WaitUntilAsync(() => item.TransferredBytes > 0);
        q.Pause(item.Id);
        await WaitUntilAsync(() => item.State == TransferState.Paused);
        Assert.True(File.Exists(dir.Combine("p.bin.ferrypart")));
        q.Resume(item.Id);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("p.bin")));
        Assert.True(server.ReadOffsets.Last() > 0, "resume should continue from the partial file");
    }

    [Fact]
    public async Task Cancel_removes_partial_file()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { ChunkDelay = TimeSpan.FromMilliseconds(5) };
        server.Files["/c.bin"] = new byte[2 * 1024 * 1024];
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueDownload("/c.bin", dir.Combine("c.bin"));
        await WaitUntilAsync(() => item.TransferredBytes > 0);
        q.Cancel(item.Id);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Cancelled, item.State);
        Assert.False(File.Exists(dir.Combine("c.bin.ferrypart")));
        Assert.False(File.Exists(dir.Combine("c.bin")));
    }

    [Fact]
    public async Task Parallelism_one_runs_one_at_a_time()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { ChunkDelay = TimeSpan.FromMilliseconds(1) };
        for (var i = 0; i < 4; i++) server.Files[$"/f{i}.bin"] = new byte[300_000];
        await using var q = new TransferQueue(server.Connect, 1);
        var maxRunning = 0;
        var items = Enumerable.Range(0, 4).Select(i => q.EnqueueDownload($"/f{i}.bin", dir.Combine($"f{i}.bin"))).ToList();
        foreach (var it in items)
            it.PropertyChanged += (_, _) => { var r = q.Items.Count(x => x.State == TransferState.Running); if (r > maxRunning) maxRunning = r; };
        await q.WhenIdleAsync(Ct);
        Assert.All(items, i => Assert.Equal(TransferState.Completed, i.State));
        Assert.Equal(1, maxRunning);
    }

    [Fact]
    public async Task Folder_upload_and_download_mirror_the_tree()
    {
        await using var s = await TestServer.StartAsync();
        var src = s.Data.Combine("src");
        var files = new[] { "a.txt", "b.bin", "x/c.txt", "x/y/d.txt", "x/y/lagu raya.mp3", "x/y/e.txt", "x/f.txt", "g.txt", "x/y/h.txt", "x/i.txt" };
        foreach (var f in files)
        {
            var p = Path.Combine(src, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, RandomNumberGenerator.GetBytes(1000 + f.Length));
        }
        var profile = new ConnectionProfile("127.0.0.1", s.Port, Protocol.Ftp, TestServer.User, TestServer.Pass);
        await using var q = new TransferQueue(() => RemoteFactory.Create(profile, new FakeTrust(true)), 2);
        await q.EnqueueFolderUploadAsync(src, "/up", Ct);
        await q.WhenIdleAsync(Ct);
        foreach (var f in files) Assert.Equal(File.ReadAllBytes(Path.Combine(src, f)), File.ReadAllBytes(s.Root.Combine("up", f)));

        var dst = s.Data.Combine("dst");
        await q.EnqueueFolderDownloadAsync("/up", dst, Ct);
        await q.WhenIdleAsync(Ct);
        foreach (var f in files) Assert.Equal(File.ReadAllBytes(Path.Combine(src, f)), File.ReadAllBytes(Path.Combine(dst, f)));
        Assert.All(q.Items, i => Assert.Equal(TransferState.Completed, i.State));
    }

    [Fact]
    public async Task Five_failures_mark_failed_then_retry_requeues()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailEveryRead = 5 };
        server.Files["/x.bin"] = [1, 2, 3];
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var item = q.EnqueueDownload("/x.bin", dir.Combine("x.bin"));
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal(5, item.Attempts);
        Assert.Contains("unreachable", item.Error);

        q.RetryFailed();
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(dir.Combine("x.bin")));
    }

    [Fact]
    public async Task Existing_file_with_skip_is_skipped()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/same.bin"] = [1, 2, 3, 4];
        File.WriteAllBytes(dir.Combine("same.bin"), [1, 2, 3, 4]);
        await using var q = new TransferQueue(server.Connect, 1, ConflictAction.Skip);
        var item = q.EnqueueDownload("/same.bin", dir.Combine("same.bin"));
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Skipped, item.State);
        Assert.Empty(server.ReadOffsets);
    }

    [Fact]
    public async Task Upload_interrupted_mid_write_resumes_its_own_partial()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailWriteAfterBytesOnce = 600_000 };
        var data = RandomNumberGenerator.GetBytes(1_500_000);
        File.WriteAllBytes(dir.Combine("u.bin"), data);
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var item = q.EnqueueUpload(dir.Combine("u.bin"), "/u.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(2, item.Attempts);
        Assert.Equal(data, server.Files["/u.bin"]);
    }

    // ---- C1: never append onto a file Ferry did not write

    [Fact]
    public async Task Upload_over_older_smaller_file_asks_by_default_and_leaves_it_untouched()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var old = RandomNumberGenerator.GetBytes(4000);
        server.Files["/game.pkg"] = old;
        File.WriteAllBytes(dir.Combine("game.pkg"), RandomNumberGenerator.GetBytes(10_000));
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueUpload(dir.Combine("game.pkg"), "/game.pkg");
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.NeedsDecision, item.State);
        Assert.Equal(old, server.Files["/game.pkg"]);
    }

    [Fact]
    public async Task Resolving_ask_with_overwrite_replaces_the_whole_file()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/game.pkg"] = RandomNumberGenerator.GetBytes(4000);
        var fresh = RandomNumberGenerator.GetBytes(10_000);
        File.WriteAllBytes(dir.Combine("game.pkg"), fresh);
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueUpload(dir.Combine("game.pkg"), "/game.pkg");
        await q.WhenIdleAsync(Ct);
        q.Resolve(item.Id, ConflictAction.Overwrite);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(fresh, server.Files["/game.pkg"]);
    }

    [Fact]
    public async Task Overwrite_still_overwrites_when_first_attempt_failed_before_writing()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailOpenWriteOnce = true };
        server.Files["/game.pkg"] = RandomNumberGenerator.GetBytes(4000);
        var fresh = RandomNumberGenerator.GetBytes(10_000);
        File.WriteAllBytes(dir.Combine("game.pkg"), fresh);
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, ConflictAction.Overwrite, time);
        var item = q.EnqueueUpload(dir.Combine("game.pkg"), "/game.pkg");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(fresh, server.Files["/game.pkg"]);
    }

    [Fact]
    public async Task Download_over_same_size_different_file_asks_instead_of_skipping()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = [9, 9, 9, 9];
        File.WriteAllBytes(dir.Combine("a.bin"), [1, 2, 3, 4]);
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.NeedsDecision, item.State);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(dir.Combine("a.bin")));
    }

    [Fact]
    public async Task Download_over_smaller_existing_file_with_overwrite_is_not_appended()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        var data = RandomNumberGenerator.GetBytes(10_000);
        server.Files["/a.bin"] = data;
        File.WriteAllBytes(dir.Combine("a.bin"), RandomNumberGenerator.GetBytes(3000));
        await using var q = new TransferQueue(server.Connect, 1, ConflictAction.Overwrite);
        var item = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("a.bin")));
        Assert.Equal([0L], server.ReadOffsets.ToArray());
    }

    [Fact]
    public async Task Rename_keeps_existing_and_writes_new_name()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.txt"] = [1];
        File.WriteAllBytes(dir.Combine("a.txt"), [2, 2]);
        await using var q = new TransferQueue(server.Connect, 1, ConflictAction.Rename);
        var item = q.EnqueueUpload(dir.Combine("a.txt"), "/a.txt");
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(new byte[] { 1 }, server.Files["/a.txt"]);
        Assert.Equal(new byte[] { 2, 2 }, server.Files["/a (1).txt"]);
        Assert.Equal("/a (1).txt", item.RemotePath);
    }

    // ---- I6: wrong password is not retried

    [Fact]
    public async Task Wrong_password_fails_at_once_without_retries()
    {
        await using var s = await TestServer.StartAsync();
        var local = s.Data.Combine("x.bin");
        File.WriteAllBytes(local, [1]);
        var profile = new ConnectionProfile("127.0.0.1", s.Port, Protocol.Ftp, TestServer.User, "salah");
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(() => RemoteFactory.Create(profile, new FakeTrust(true)), 1, time: time);
        var item = q.EnqueueUpload(local, "/x.bin");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.Equal(1, item.Attempts);
    }

    // ---- I7: server that cannot append (no APPE) restarts from zero instead of failing

    [Fact]
    public async Task Resume_not_supported_restarts_from_zero()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { FailWriteAfterBytesOnce = 500_000, AppendUnsupported = true };
        var data = RandomNumberGenerator.GetBytes(1_200_000);
        File.WriteAllBytes(dir.Combine("p.elf"), data);
        var time = new FakeTimeProvider();
        await using var q = new TransferQueue(server.Connect, 1, time: time);
        var item = q.EnqueueUpload(dir.Combine("p.elf"), "/p.elf");
        await DriveAsync(q, time);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, server.Files["/p.elf"]);
    }

    [Fact]
    public async Task Cancel_pause_and_dispose_racing_with_completion_never_throw()
    {
        for (var round = 0; round < 20; round++)
        {
            using var dir = new TempDir();
            var server = new MemoryServer();
            for (var i = 0; i < 30; i++) server.Files[$"/t{i}.bin"] = [1];
            var q = new TransferQueue(server.Connect, 4);
            var items = Enumerable.Range(0, 30).Select(i => q.EnqueueDownload($"/t{i}.bin", dir.Combine($"t{i}.bin"))).ToList();
            var hammer = Task.Run(() =>
            {
                for (var k = 0; k < 200; k++)
                    foreach (var it in items) { if (k % 2 == 0) q.Pause(it.Id); else q.Cancel(it.Id); }
            });
            await hammer;
            await q.DisposeAsync();
        }
    }

    [Fact]
    public async Task Snapshot_and_remove_finished()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = [1, 2, 3];
        server.Files["/exists.bin"] = [9];
        File.WriteAllBytes(dir.Combine("exists.bin"), [8]);
        await using var q = new TransferQueue(server.Connect, 1);
        var done = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        var ask = q.EnqueueDownload("/exists.bin", dir.Combine("exists.bin"));
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, done.State);
        Assert.Equal(TransferState.NeedsDecision, ask.State);
        Assert.Equal([done.Id, ask.Id], q.Snapshot().Select(i => i.Id));

        q.RemoveFinished();
        Assert.Equal([ask.Id], q.Snapshot().Select(i => i.Id));
    }

    [Fact]
    public async Task WhenIdle_returns_after_dispose_even_with_queued_items()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        for (var i = 0; i < 20; i++) server.Files[$"/f{i}.bin"] = new byte[10];
        var q = new TransferQueue(server.Connect, 1);
        for (var i = 0; i < 20; i++) q.EnqueueDownload($"/f{i}.bin", dir.Combine($"f{i}.bin"));
        await q.DisposeAsync();
        await q.WhenIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Cancel_works_on_an_item_waiting_for_a_decision()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = [9];
        File.WriteAllBytes(dir.Combine("a.bin"), [1, 2]);
        await using var q = new TransferQueue(server.Connect, 1);
        var item = q.EnqueueUpload(dir.Combine("a.bin"), "/a.bin");
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.NeedsDecision, item.State);
        q.Cancel(item.Id);
        Assert.Equal(TransferState.Cancelled, item.State);
        Assert.Equal([9], server.Files["/a.bin"]);
    }

    // ---- local side through IFileSystem (no disk)

    private static byte[] MemRead(IFileSystem fs, string path)
    {
        using var st = fs.OpenRead(path);
        using var m = new MemoryStream();
        st.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public async Task Download_pause_resume_into_a_non_disk_file_system()
    {
        var fs = new MemoryFileSystem(@"M:\dl");
        var server = new MemoryServer { ChunkDelay = TimeSpan.FromMilliseconds(5) };
        var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        server.Files["/p.bin"] = data;
        await using var q = new TransferQueue(server.Connect, 1, local: fs);
        var item = q.EnqueueDownload("/p.bin", @"M:\dl\p.bin");
        await WaitUntilAsync(() => item.TransferredBytes > 0);
        q.Pause(item.Id);
        await WaitUntilAsync(() => item.State == TransferState.Paused);
        Assert.NotNull(fs.Stat(@"M:\dl\p.bin.ferrypart"));
        q.Resume(item.Id);
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(data, MemRead(fs, @"M:\dl\p.bin"));
        Assert.Null(fs.Stat(@"M:\dl\p.bin.ferrypart"));
        Assert.True(server.ReadOffsets.Last() > 0, "resume should continue from the partial file");
    }

    [Fact]
    public async Task Upload_and_folder_transfers_through_a_non_disk_file_system()
    {
        var fs = new MemoryFileSystem(@"M:\src\sub", @"M:\back");
        using (var w = fs.OpenWrite(@"M:\src\a.bin", FsWriteMode.Truncate)) w.Write([1, 2, 3]);
        using (var w = fs.OpenWrite(@"M:\src\sub\b.bin", FsWriteMode.Truncate)) w.Write([4]);
        var server = new MemoryServer();
        await using var q = new TransferQueue(server.Connect, 2, local: fs);

        await q.EnqueueFolderUploadAsync(@"M:\src", "/up", Ct);
        await q.WhenIdleAsync(Ct);
        Assert.Equal([1, 2, 3], server.Files["/up/a.bin"]);
        Assert.Equal([4], server.Files["/up/sub/b.bin"]);

        await q.EnqueueFolderDownloadAsync("/up", @"M:\back\up", Ct);
        await q.WhenIdleAsync(Ct);
        Assert.Equal([4], MemRead(fs, @"M:\back\up\sub\b.bin"));
        Assert.All(q.Snapshot(), i => Assert.Equal(TransferState.Completed, i.State));
    }

    [Fact]
    public async Task Existing_local_target_is_detected_through_the_file_system()
    {
        var fs = new MemoryFileSystem(@"M:\dl");
        using (var w = fs.OpenWrite(@"M:\dl\x.bin", FsWriteMode.Truncate)) w.Write([9]);
        var server = new MemoryServer();
        server.Files["/x.bin"] = [1, 2];
        await using var q = new TransferQueue(server.Connect, 1, local: fs);
        var item = q.EnqueueDownload("/x.bin", @"M:\dl\x.bin");
        await q.WhenIdleAsync(Ct);
        Assert.Equal(TransferState.NeedsDecision, item.State);
        q.Resolve(item.Id, ConflictAction.Rename);
        await q.WhenIdleAsync(Ct);
        Assert.Equal([9], MemRead(fs, @"M:\dl\x.bin"));
        Assert.Equal([1, 2], MemRead(fs, item.LocalPath));
        Assert.NotEqual(@"M:\dl\x.bin", item.LocalPath);
    }
}
