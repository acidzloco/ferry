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
}
