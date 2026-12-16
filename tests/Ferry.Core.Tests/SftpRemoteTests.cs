using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Xunit.Abstractions;

namespace Ferry.Core.Tests;

/// <summary>
/// Integration tests against a real SFTP server named by FERRY_SFTP_TEST="host:port:user:password"
/// (see tools/sftp_test_server.py). Without it these tests return early and say so.
/// </summary>
public class SftpRemoteTests(ITestOutputHelper output)
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private ConnectionProfile? Profile(string? pin = null)
    {
        var env = Environment.GetEnvironmentVariable("FERRY_SFTP_TEST");
        if (string.IsNullOrEmpty(env)) { output.WriteLine("SFTP tests skipped (FERRY_SFTP_TEST not set)"); return null; }
        var p = env.Split(':', 4);
        return new ConnectionProfile(p[0], int.Parse(p[1]), Protocol.Sftp, p[2], p[3], PinnedFingerprint: pin);
    }

    private static async Task<SftpRemote> ConnectAsync(ConnectionProfile p, ICertificateTrust? trust = null)
    {
        var r = new SftpRemote(p, trust ?? new FakeTrust(true));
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
    public void Host_key_fingerprint_is_sha256_colon_hex()
    {
        var key = Enumerable.Range(0, 50).Select(i => (byte)i).ToArray();
        Assert.Equal(CertificateProvider.FormatFingerprint(SHA256.HashData(key)), SftpRemote.HostKeyFingerprint(key));
    }

    [Fact]
    public async Task Roundtrip_resume_rename_delete_and_list()
    {
        if (Profile() is not { } p) return;
        await using var r = await ConnectAsync(p);
        Assert.True(r.IsConnected);
        Assert.NotNull(r.Fingerprint);
        var dir = "/t" + Guid.NewGuid().ToString("N")[..8];
        await r.CreateDirectoryAsync(dir, Ct);

        var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        await WriteAsync(r, dir + "/a.bin", data[..700_000]);
        await WriteAsync(r, dir + "/a.bin", data[700_000..], offset: 700_000);
        Assert.Equal(data, await ReadAllAsync(r, dir + "/a.bin"));
        Assert.Equal(data[1000..], await ReadAllAsync(r, dir + "/a.bin", 1000));

        var listed = await r.ListAsync(dir, Ct);
        var entry = Assert.Single(listed);
        Assert.Equal("a.bin", entry.Name);
        Assert.Equal(data.Length, entry.Size);
        Assert.Equal(dir + "/a.bin", entry.FullPath);

        await r.RenameAsync(dir + "/a.bin", dir + "/lagu raya.bin", Ct);
        Assert.Equal(data.Length, (await r.StatAsync(dir + "/lagu raya.bin", Ct))!.Size);
        Assert.Null(await r.StatAsync(dir + "/a.bin", Ct));

        await r.CreateDirectoryAsync(dir + "/sub", Ct);
        await WriteAsync(r, dir + "/sub/x.txt", [1, 2]);
        await r.DeleteFileAsync(dir + "/lagu raya.bin", Ct);
        await r.DeleteDirectoryAsync(dir, recursive: true, Ct);
        Assert.Null(await r.StatAsync(dir, Ct));
    }

    [Fact]
    public async Task Unknown_host_key_refused_when_user_says_no()
    {
        if (Profile() is not { } p) return;
        var no = new FakeTrust(false);
        var r = new SftpRemote(p, no);
        await using (r) await Assert.ThrowsAnyAsync<Exception>(() => r.ConnectAsync(Ct));
        Assert.Single(no.Asked);
        Assert.False(r.IsConnected);
    }

    [Fact]
    public async Task Pinned_key_connects_and_wrong_pin_throws_mismatch()
    {
        if (Profile() is not { } p) return;
        string fp;
        await using (var first = await ConnectAsync(p)) fp = first.Fingerprint!;

        var silent = new FakeTrust(false);
        await using (var pinned = await ConnectAsync(p with { PinnedFingerprint = fp }, silent)) Assert.True(pinned.IsConnected);
        Assert.Empty(silent.Asked);

        var wrong = new SftpRemote(p with { PinnedFingerprint = string.Join(':', Enumerable.Repeat("AB", 32)) }, new FakeTrust(true));
        await using (wrong)
        {
            var ex = await Assert.ThrowsAsync<FingerprintMismatchException>(() => wrong.ConnectAsync(Ct));
            Assert.Equal(fp, ex.Actual);
        }
    }
}
