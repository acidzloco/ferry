using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;

namespace Ferry.Core.Tests.Push;

public class PushRemoteTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static async Task<IRemoteFileSystem> ConnectAsync(Ps5Fake fake, ConnectionProfile? profile = null)
    {
        var remote = new PushRemote(RemoteFactory.Create(profile ?? fake.Profile, Ps5Fake.NoTrust));
        await remote.ConnectAsync(Ct);
        return remote;
    }

    private static async Task WriteAsync(IRemoteFileSystem remote, string path, int size)
    {
        await using var s = await remote.OpenWriteAsync(path, 0, Ct);
        await s.WriteAsync(new byte[size], Ct);
    }

    [Fact]
    public async Task Missing_target_folders_are_created_once()
    {
        await using var fake = await Ps5Fake.StartAsync();
        await using var remote = await ConnectAsync(fake);
        await WriteAsync(remote, "/data/ferry/games/a.bin", 1000);
        await WriteAsync(remote, "/data/ferry/games/b.bin", 1000);
        Assert.Equal(1000, new FileInfo(Path.Combine(fake.Root, "data", "ferry", "games", "a.bin")).Length);
        Assert.Equal(1000, new FileInfo(Path.Combine(fake.Root, "data", "ferry", "games", "b.bin")).Length);
    }

    [Fact]
    public async Task Denied_folder_gives_target_folder_problem_with_the_reply()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.DenyFolder("/data");
        await using var remote = await ConnectAsync(fake);
        var e = await Assert.ThrowsAsync<TargetFolderProblemException>(() => WriteAsync(remote, "/data/ferry/a.bin", 10));
        Assert.StartsWith("target folder problem: ", e.Message);
        Assert.Contains("Permission denied", e.Message);
    }

    [Fact]
    public async Task Stor_550_into_existing_folder_is_a_target_problem()
    {
        await using var fake = await Ps5Fake.StartAsync();
        Directory.CreateDirectory(Path.Combine(fake.Root, "data", "ferry"));
        fake.DenyFolder("/data/ferry");
        await using var remote = await ConnectAsync(fake);
        var e = await Assert.ThrowsAsync<TargetFolderProblemException>(() => WriteAsync(remote, "/data/ferry/a.bin", 10));
        Assert.Contains("550", e.Message);
    }

    [Fact]
    public async Task Wrong_password_is_login_refused()
    {
        await using var fake = await Ps5Fake.StartAsync();
        var e = await Assert.ThrowsAsync<LoginRefusedException>(() => ConnectAsync(fake, fake.Profile with { Password = "salah" }));
        Assert.Contains("530", e.Message);
    }

    [Fact]
    public async Task Missing_file_on_size_is_not_an_error()
    {
        await using var fake = await Ps5Fake.StartAsync();
        await using var remote = await ConnectAsync(fake);
        Assert.Null(await remote.StatAsync("/data/ferry/none.bin", Ct));
    }

    [Fact]
    public async Task The_queue_does_not_retry_login_or_target_folder_problems()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.DenyFolder("/data");
        using var dir = new TempDir();
        File.WriteAllBytes(dir.Combine("a.bin"), new byte[100]);
        await using var q = new TransferQueue(() => new PushRemote(RemoteFactory.Create(fake.Profile, Ps5Fake.NoTrust)), 1);
        var target = q.EnqueueUpload(dir.Combine("a.bin"), "/data/ferry/a.bin");
        await q.WhenIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30));
        await q.DisposeAsync(); // the fake serves one session at a time, like ftpsrv
        await using var q2 = new TransferQueue(() => new PushRemote(RemoteFactory.Create(fake.Profile with { Password = "salah" }, Ps5Fake.NoTrust)), 1);
        var login = q2.EnqueueUpload(dir.Combine("a.bin"), "/x/a.bin");
        await q2.WhenIdleAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((TransferState.Failed, 1), (target.State, target.Attempts));
        Assert.IsType<TargetFolderProblemException>(target.Failure);
        Assert.Equal((TransferState.Failed, 1), (login.State, login.Attempts));
        Assert.IsType<LoginRefusedException>(login.Failure);
    }

    [Fact]
    public async Task Cancelling_a_stalled_upload_lets_go_at_once()
    {
        // A PS5 that stops taking data mid-file must not hold Ferry (and the site's one connection) until the
        // FTP timeouts: cancelling closes the data and control connections without waiting for replies.
        await using var fake = await Ps5Fake.StartAsync();
        Directory.CreateDirectory(Path.Combine(fake.Root, "data"));
        fake.PauseAfter(100_000);
        var remote = RemoteFactory.Create(fake.Profile, Ps5Fake.NoTrust);
        await remote.ConnectAsync(Ct);
        using var cts = new CancellationTokenSource();
        var upload = Task.Run(async () =>
        {
            await using var s = await remote.OpenWriteAsync("/data/a.bin", 0, cts.Token);
            for (var i = 0; i < 1000; i++) await s.WriteAsync(new byte[64 * 1024], cts.Token);
        });
        while (!fake.DataPaused) await Task.Delay(10);
        await Task.Delay(200); // the client is now blocked on a full send buffer
        cts.Cancel();
        var e = await Record.ExceptionAsync(() => upload.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(e is OperationCanceledException or IOException or ObjectDisposedException, e?.ToString());
        await remote.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        fake.ReleaseData(); // (the fake's own pause also ends once Ferry drops the control connection)
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_transfer_reply_lets_go_at_once()
    {
        // All bytes fit in the socket buffers, so the write finishes and Ferry waits for "226 transfer complete",
        // which a stalled PS5 never sends: cancelling must end that wait too.
        await using var fake = await Ps5Fake.StartAsync();
        Directory.CreateDirectory(Path.Combine(fake.Root, "data"));
        fake.PauseAfter(10_000);
        var remote = RemoteFactory.Create(fake.Profile, Ps5Fake.NoTrust);
        await remote.ConnectAsync(Ct);
        using var cts = new CancellationTokenSource();
        var wrote = new TaskCompletionSource();
        var upload = Task.Run(async () =>
        {
            await using var s = await remote.OpenWriteAsync("/data/a.bin", 0, cts.Token);
            await s.WriteAsync(new byte[30_000], cts.Token);
            wrote.SetResult();
        }); // leaving the block waits for the reply
        await wrote.Task.WaitAsync(TimeSpan.FromSeconds(10));
        while (!fake.DataPaused) await Task.Delay(10);
        await Task.Delay(200);
        cts.Cancel();
        var e = await Record.ExceptionAsync(() => upload.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(e is TimeoutException, e?.ToString());
        await remote.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        fake.ReleaseData();
    }
}
