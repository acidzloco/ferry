using System.Net;
using System.Security.Cryptography;
using FluentFTP;
using Ferry.Core.Server;
using FtpServer = Ferry.Core.Server.FtpServer;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>The whole server works on a file system that is not the disk: nothing goes around IFileSystem.</summary>
public class ServerOnMemoryFileSystemTests
{
    private static int _nextPassive = 43000;
    private const string Share = @"M:\share";

    private static async Task<(FtpServer server, MemoryFileSystem fs, TempDir data)> StartAsync()
    {
        var fs = new MemoryFileSystem(Share);
        var data = new TempDir();
        var users = new UserStore(data.Combine("users.json"));
        users.AddOrUpdate("ali", "rahsia123", Share, false);
        var first = Interlocked.Add(ref _nextPassive, 50);
        var options = new FtpServerOptions { Port = 0, BindAddress = IPAddress.Loopback, PassiveFirst = first, PassiveLast = first + 49, FileSystem = fs };
        var server = new FtpServer(options, users, CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")));
        await server.StartAsync(CancellationToken.None);
        return (server, fs, data);
    }

    private static AsyncFtpClient Client(FtpServer s)
    {
        var c = new AsyncFtpClient("127.0.0.1", "ali", "rahsia123", s.Port);
        c.Config.EncryptionMode = FtpEncryptionMode.None;
        c.Config.ConnectTimeout = c.Config.ReadTimeout = c.Config.DataConnectionConnectTimeout = 10000;
        return c;
    }

    private static byte[] Bytes(IFileSystem fs, string path)
    {
        using var s = fs.OpenRead(path);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public async Task Every_file_command_goes_through_the_file_system()
    {
        var (server, fs, data) = await StartAsync();
        await using var _ = server;
        using var __ = data;
        await using var c = Client(server);
        await c.Connect();

        await c.CreateDirectory("/games");
        Assert.True(fs.Stat(@"M:\share\games")!.IsFolder);

        var payload = RandomNumberGenerator.GetBytes(300_000);
        Assert.Equal(FtpStatus.Success, await c.UploadBytes(payload, "/games/a.pkg"));
        Assert.Equal(payload, Bytes(fs, @"M:\share\games\a.pkg"));

        var list = await c.GetListing("/games");
        Assert.Equal(300_000, Assert.Single(list, i => i.Name == "a.pkg").Size);
        Assert.Equal(300_000, await c.GetFileSize("/games/a.pkg"));
        Assert.NotEqual(DateTime.MinValue, await c.GetModifiedTime("/games/a.pkg"));

        Assert.Equal(payload, await c.DownloadBytes("/games/a.pkg", CancellationToken.None));
        await using (var partial = await c.OpenRead("/games/a.pkg", FtpDataType.Binary, 100_000))
        {
            var rest = new MemoryStream();
            await partial.CopyToAsync(rest);
            Assert.Equal(payload[100_000..], rest.ToArray());
        }
        await c.GetReply();

        await c.Rename("/games/a.pkg", "/games/b.pkg");
        Assert.Null(fs.Stat(@"M:\share\games\a.pkg"));
        Assert.NotNull(fs.Stat(@"M:\share\games\b.pkg"));

        await c.DeleteFile("/games/b.pkg");
        Assert.Null(fs.Stat(@"M:\share\games\b.pkg"));
        await c.DeleteDirectory("/games");
        Assert.Null(fs.Stat(@"M:\share\games"));
        Assert.False(Directory.Exists(Share));
    }

    [Fact]
    public async Task Resumed_upload_keeps_the_first_bytes()
    {
        var (server, fs, data) = await StartAsync();
        await using var _ = server;
        using var __ = data;
        var payload = RandomNumberGenerator.GetBytes(200_000);
        using (var w = fs.OpenWrite(@"M:\share\r.bin", FsWriteMode.Truncate)) w.Write(payload, 0, 50_000);
        await using var c = Client(server);
        await c.Connect();
        Assert.Equal(FtpStatus.Success, await c.UploadBytes(payload, "/r.bin", FtpRemoteExists.Resume));
        Assert.Equal(payload, Bytes(fs, @"M:\share\r.bin"));
    }
}
