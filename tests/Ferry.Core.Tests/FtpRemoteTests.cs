using System.Security.Cryptography;
using System.Text;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public sealed class FakeTrust(bool answer) : ICertificateTrust
{
    public List<string> Asked { get; } = [];
    public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256)
    {
        Asked.Add(fingerprintSha256);
        return Task.FromResult(answer);
    }
}

public class FtpRemoteTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static ConnectionProfile Profile(TestServer s, Protocol p = Protocol.Ftp, string? pin = null) =>
        new("127.0.0.1", s.Port, p, TestServer.User, TestServer.Pass, PinnedFingerprint: pin);

    private static async Task<IRemoteFileSystem> ConnectAsync(TestServer s, Protocol p = Protocol.Ftp, string? pin = null, ICertificateTrust? trust = null)
    {
        var r = RemoteFactory.Create(Profile(s, p, pin), trust ?? new FakeTrust(true));
        await r.ConnectAsync(Ct);
        return r;
    }

    private static async Task<byte[]> ReadAllAsync(IRemoteFileSystem r, string path, long offset = 0)
    {
        await using var st = await r.OpenReadAsync(path, offset, Ct);
        using var ms = new MemoryStream();
        await st.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static async Task WriteAsync(IRemoteFileSystem r, string path, byte[] data, long offset = 0)
    {
        await using var st = await r.OpenWriteAsync(path, offset, Ct);
        await st.WriteAsync(data);
    }

    [Fact]
    public async Task Connect_and_list()
    {
        await using var s = await TestServer.StartAsync();
        Directory.CreateDirectory(s.Root.Combine("folder"));
        File.WriteAllBytes(s.Root.Combine("f.bin"), new byte[42]);
        await using var r = await ConnectAsync(s);
        Assert.True(r.IsConnected);
        var list = await r.ListAsync("/", Ct);
        Assert.Contains(list, e => e is { Name: "folder", IsDirectory: true, FullPath: "/folder" });
        Assert.Contains(list, e => e is { Name: "f.bin", IsDirectory: false, Size: 42 });
        Assert.DoesNotContain(list, e => e.Name is "." or "..");
    }

    [Fact]
    public async Task Read_from_offset()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(5000);
        File.WriteAllBytes(s.Root.Combine("r.bin"), data);
        await using var r = await ConnectAsync(s);
        Assert.Equal(data[1000..], await ReadAllAsync(r, "/r.bin", 1000));
        Assert.Equal(data, await ReadAllAsync(r, "/r.bin")); // connection still usable after a stream
    }

    [Fact]
    public async Task Write_then_resume_appends()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(4000);
        await using var r = await ConnectAsync(s);
        await WriteAsync(r, "/w.bin", data[..1500]);
        await WriteAsync(r, "/w.bin", data[1500..], offset: 1500);
        Assert.Equal(data, File.ReadAllBytes(s.Root.Combine("w.bin")));
        await WriteAsync(r, "/w.bin", [1, 2, 3]); // offset 0 truncates
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(s.Root.Combine("w.bin")));
    }

    [Fact]
    public async Task Rename_delete_mkdir_rmdir_and_stat()
    {
        await using var s = await TestServer.StartAsync();
        await using var r = await ConnectAsync(s);
        await WriteAsync(r, "/a.txt", [1]);
        await r.RenameAsync("/a.txt", "/b.txt", Ct);
        Assert.True(File.Exists(s.Root.Combine("b.txt")));
        var stat = await r.StatAsync("/b.txt", Ct);
        Assert.NotNull(stat);
        Assert.Equal(1, stat!.Size);
        Assert.Null(await r.StatAsync("/missing.txt", Ct));
        await r.DeleteFileAsync("/b.txt", Ct);
        Assert.False(File.Exists(s.Root.Combine("b.txt")));

        await r.CreateDirectoryAsync("/d1", Ct);
        await r.CreateDirectoryAsync("/d1/d2", Ct);
        await WriteAsync(r, "/d1/d2/x.bin", [5]);
        Assert.True((await r.StatAsync("/d1", Ct))!.IsDirectory);
        await r.DeleteDirectoryAsync("/d1", recursive: true, Ct);
        Assert.False(Directory.Exists(s.Root.Combine("d1")));
    }

    [Fact]
    public async Task Legacy_server_list_upload_download()
    {
        await using var s = await TestServer.StartAsync(o => o.LegacyMode = true);
        Directory.CreateDirectory(s.Root.Combine("payloads"));
        await using var r = await ConnectAsync(s);
        var data = RandomNumberGenerator.GetBytes(200_000);
        await WriteAsync(r, "/payloads/p.elf", data);
        var list = await r.ListAsync("/payloads", Ct);
        Assert.Contains(list, e => e is { Name: "p.elf", Size: 200_000 });
        Assert.Contains(await r.ListAsync("/", Ct), e => e is { Name: "payloads", IsDirectory: true });
        Assert.Equal(data, await ReadAllAsync(r, "/payloads/p.elf"));
        Assert.Equal(200_000, (await r.StatAsync("/payloads/p.elf", Ct))!.Size);
    }

    [Fact]
    public async Task Unicode_and_space_names_roundtrip_legacy_server()
    {
        await using var s = await TestServer.StartAsync(o => o.LegacyMode = true);
        await using var r = await ConnectAsync(s);
        string[] names = ["lagu raya 2026.mp3", "ジ.txt", "😀.bin"];
        foreach (var n in names) await WriteAsync(r, "/" + n, Encoding.UTF8.GetBytes(n));
        var listed = (await r.ListAsync("/", Ct)).Select(e => e.Name).ToHashSet();
        foreach (var n in names)
        {
            Assert.Contains(n, listed);
            Assert.Equal(n, Encoding.UTF8.GetString(await ReadAllAsync(r, "/" + n)));
        }
    }

    [Fact]
    public async Task Ftps_with_correct_pin_connects_without_asking()
    {
        await using var s = await TestServer.StartAsync();
        var trust = new FakeTrust(false);
        await using var r = await ConnectAsync(s, Protocol.FtpsExplicit, CertificateProvider.Fingerprint(s.Certificate), trust);
        Assert.Empty(trust.Asked);
        Assert.NotNull(await r.ListAsync("/", Ct));
        Assert.Equal(CertificateProvider.Fingerprint(s.Certificate), r.Fingerprint);
    }

    [Fact]
    public async Task Ftps_with_wrong_pin_throws_mismatch()
    {
        await using var s = await TestServer.StartAsync();
        var wrong = string.Join(':', Enumerable.Repeat("AA", 32));
        var r = RemoteFactory.Create(Profile(s, Protocol.FtpsExplicit, wrong), new FakeTrust(true));
        await using var _ = r;
        var ex = await Assert.ThrowsAsync<FingerprintMismatchException>(() => r.ConnectAsync(Ct));
        Assert.Equal(CertificateProvider.Fingerprint(s.Certificate), ex.Actual);
    }

    [Fact]
    public async Task Unknown_cert_asks_user_and_respects_answer()
    {
        await using var s = await TestServer.StartAsync();
        var no = new FakeTrust(false);
        var r1 = RemoteFactory.Create(Profile(s, Protocol.FtpsExplicit), no);
        await using (r1) await Assert.ThrowsAnyAsync<Exception>(() => r1.ConnectAsync(Ct));
        Assert.Equal([CertificateProvider.Fingerprint(s.Certificate)], no.Asked);
        Assert.False(r1.IsConnected);

        var yes = new FakeTrust(true);
        await using var r2 = await ConnectAsync(s, Protocol.FtpsExplicit, trust: yes);
        Assert.Single(yes.Asked);
        Assert.True(r2.IsConnected);
        Assert.Equal(CertificateProvider.Fingerprint(s.Certificate), r2.Fingerprint);
    }

    [Fact]
    public void Factory_picks_sftp_for_sftp()
    {
        var r = RemoteFactory.Create(new ConnectionProfile("h", 22, Protocol.Sftp, "u"), new FakeTrust(true));
        Assert.IsType<SftpRemote>(r);
    }

    [Fact]
    public async Task Resume_works_when_server_has_no_SIZE()
    {
        await using var s = await TestServer.StartAsync(o => o.DisabledCommands.Add("SIZE"));
        var data = RandomNumberGenerator.GetBytes(3000);
        await using var r = await ConnectAsync(s);
        await WriteAsync(r, "/n.bin", data[..1000]);
        await WriteAsync(r, "/n.bin", data[1000..], offset: 1000);
        Assert.Equal(data, File.ReadAllBytes(s.Root.Combine("n.bin")));
    }

    [Fact]
    public async Task Server_without_APPE_reports_resume_not_supported()
    {
        await using var s = await TestServer.StartAsync(o => o.DisabledCommands.Add("APPE"));
        await using var r = await ConnectAsync(s);
        await WriteAsync(r, "/n.bin", [1, 2, 3]);
        await Assert.ThrowsAsync<ResumeNotSupportedException>(() => r.OpenWriteAsync("/n.bin", 3, CancellationToken.None));
        Assert.Equal(new byte[] { 4 }, await WriteThenRead(r));
    }

    private static async Task<byte[]> WriteThenRead(IRemoteFileSystem r)
    {
        await WriteAsync(r, "/after.bin", [4]); // connection still usable
        return await ReadAllAsync(r, "/after.bin");
    }

    [Fact]
    public async Task List_missing_folder_throws_but_empty_folder_lists_empty()
    {
        await using var s = await TestServer.StartAsync();
        Directory.CreateDirectory(Path.Combine(s.Root.Path, "empty"));
        await using var r = await ConnectAsync(s);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => r.ListAsync("/nope", CancellationToken.None));
        Assert.Empty(await r.ListAsync("/empty", CancellationToken.None));
        Assert.Null(await r.StatAsync("/nope/x.bin", CancellationToken.None));
    }

    [Fact]
    public async Task List_after_server_died_throws_IOException_not_NullReference()
    {
        var s = await TestServer.StartAsync();
        await using var r = await ConnectAsync(s);
        await r.ListAsync("/", CancellationToken.None);
        await s.DisposeAsync();
        var ex = await Record.ExceptionAsync(() => r.ListAsync("/", CancellationToken.None));
        Assert.NotNull(ex);
        Assert.IsNotType<NullReferenceException>(ex);
    }

    [Fact]
    public async Task Every_operation_after_server_died_throws_IOException_not_NullReference()
    {
        var s = await TestServer.StartAsync();
        File.WriteAllBytes(s.Root.Combine("f.bin"), [1]);
        await using var r = await ConnectAsync(s);
        await r.ListAsync("/", CancellationToken.None);
        await s.DisposeAsync();
        var ops = new Func<Task>[]
        {
            () => r.StatAsync("/f.bin", CancellationToken.None),
            () => r.CreateDirectoryAsync("/d", CancellationToken.None),
            () => r.RenameAsync("/f.bin", "/g.bin", CancellationToken.None),
            () => r.DeleteFileAsync("/f.bin", CancellationToken.None),
            () => r.DeleteDirectoryAsync("/d", false, CancellationToken.None),
            () => r.DeleteDirectoryAsync("/d", true, CancellationToken.None),
            () => r.OpenReadAsync("/f.bin", 0, CancellationToken.None),
            () => r.OpenWriteAsync("/f.bin", 0, CancellationToken.None),
        };
        foreach (var op in ops)
        {
            var ex = await Record.ExceptionAsync(op);
            Assert.NotNull(ex);
            Assert.False(ex is NullReferenceException, $"NullReferenceException leaked: {ex}");
        }
    }

    [Fact]
    public async Task Lost_connection_guard_turns_NullReference_into_IOException()
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => FtpRemote.Guarded<int>("host", () => throw new NullReferenceException()));
        Assert.Contains("host", ex.Message);
        Assert.IsType<NullReferenceException>(ex.InnerException);
        Assert.Equal(7, await FtpRemote.Guarded("host", () => Task.FromResult(7)));
    }
}
