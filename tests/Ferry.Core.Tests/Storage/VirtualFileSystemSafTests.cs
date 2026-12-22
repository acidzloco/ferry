using System.Net;
using System.Net.Sockets;
using System.Text;
using Ferry.Core.Server;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Storage;

/// <summary>The FTP path jail over a granted Android SAF tree ("saf:key/a/b"): the path layer must work without
/// System.IO paths, and refuse escapes the same way it does on a PC folder.</summary>
public class VirtualFileSystemSafTests
{
    private const string Root = "saf:k1";
    private readonly FakeSafDocuments _docs = new();
    private SafFileSystem Fs() => new(Root, FakeSafDocuments.Tree, _docs, "Ferry share");

    [Fact]
    public void Resolves_the_root_and_children_inside_the_granted_tree()
    {
        var fs = Fs();
        using (var w = fs.OpenWrite(fs.Combine(Root, "a.txt"), FsWriteMode.Truncate)) w.Write([1, 2, 3]);
        fs.CreateFolder(fs.Combine(Root, "docs"));
        var vfs = new VirtualFileSystem(Root, fs);

        Assert.True(vfs.TryResolve("/", out var root, out var vroot));
        Assert.Equal(Root, root);
        Assert.Equal("/", vroot);
        Assert.True(vfs.IsRoot(root));

        Assert.True(vfs.TryResolve("/a.txt", out var file, out var vfile));
        Assert.Equal("saf:k1/a.txt", file);
        Assert.Equal("/a.txt", vfile);
        Assert.False(vfs.IsRoot(file));

        Assert.True(vfs.TryResolve("docs/sub/../b.txt", out var b, out var vb)); // ".." stays inside the tree
        Assert.Equal("saf:k1/docs/b.txt", b);
        Assert.Equal("/docs/b.txt", vb);

        Assert.True(vfs.TryChangeDirectory("docs"));
        Assert.Equal("/docs", vfs.Cwd);
        Assert.True(vfs.TryResolve("c.txt", out var c, out var vc)); // relative to the cwd
        Assert.Equal("saf:k1/docs/c.txt", c);
        Assert.Equal("/docs/c.txt", vc);
    }

    [Theory]
    [InlineData("/../etc/passwd")]
    [InlineData("/a/../../b")]
    [InlineData("/docs/../../out")]
    [InlineData("C:/Windows")]
    [InlineData("/a:b")]
    [InlineData("/a\u0001b")]
    [InlineData("\\\\server\\share")]
    public void Escapes_and_windows_paths_are_refused(string ftpPath)
    {
        var fs = Fs();
        fs.CreateFolder(fs.Combine(Root, "docs"));
        var vfs = new VirtualFileSystem(Root, fs);

        Assert.False(vfs.TryResolve(ftpPath, out _, out _));
    }

    [Fact]
    public async Task A_saf_root_needs_the_phone_storage_file_system()
    {
        Assert.Throws<ArgumentException>(() => new VirtualFileSystem(Root)); // LocalDiskFileSystem can't serve "saf:..."

        // And an FTP login for such a user is refused instead of exposing a relative folder.
        var users = new UserStore(Path.Combine(Path.GetTempPath(), "ferry-saf-users-" + Guid.NewGuid().ToString("N") + ".json"));
        users.AddOrUpdate("ali", "rahsia123", Root, readOnly: false); // the store accepts a SAF root (its tree is the jail)
        var options = new FtpServerOptions { Port = 0, PassiveFirst = 45000, PassiveLast = 45020, BindAddress = IPAddress.Loopback };
        await using var server = new FtpServer(options, users,
            CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")));
        var log = new List<string>();
        server.Activity += m => { lock (log) log.Add(m); };
        await server.StartAsync(CancellationToken.None);

        var (raw, _) = await RawFtp.ConnectAsync(server.Port);
        using (raw)
        {
            await raw.SendAsync("USER ali");
            Assert.StartsWith("530", await raw.SendAsync("PASS rahsia123")); // "saf:k1" is no folder on the disk
        }
        lock (log) Assert.True(log.Any(m => m.Contains("Failed login for 'ali'")), "log: " + string.Join(" | ", log));
    }

    [Fact]
    public async Task Over_ftp_a_saf_folder_lists_downloads_and_uploads_inside_its_tree_only()
    {
        var fs = Fs();
        using (var w = fs.OpenWrite(fs.Combine(Root, "hello.txt"), FsWriteMode.Truncate)) w.Write("hi from the phone"u8);
        var users = new UserStore(Path.Combine(Path.GetTempPath(), "ferry-saf-users-" + Guid.NewGuid().ToString("N") + ".json"));
        users.AddOrUpdate("ali", "rahsia123", Root, readOnly: false);
        var options = new FtpServerOptions
        {
            Port = 0, PassiveFirst = 45021, PassiveLast = 45040, BindAddress = IPAddress.Loopback, FileSystem = fs,
        };
        await using var server = new FtpServer(options, users,
            CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")));
        await server.StartAsync(CancellationToken.None);

        var (raw, _) = await RawFtp.ConnectAsync(server.Port);
        using (raw)
        {
            await raw.SendAsync("USER ali");
            Assert.StartsWith("230", await raw.SendAsync("PASS rahsia123"));
            Assert.StartsWith("257 \"/\"", await raw.SendAsync("PWD"));

            var listing = await ListAsync(raw);
            Assert.Contains("hello.txt", listing);

            var data = await PasvDataAsync(raw, "RETR hello.txt");
            Assert.Equal("hi from the phone", Encoding.UTF8.GetString(data));

            var upload = await PasvStoreAsync(raw, "STOR up.txt", "from the pc"u8.ToArray());
            Assert.True(upload);
            using (var r = fs.OpenRead("saf:k1/up.txt"))
            using (var m = new MemoryStream())
            {
                r.CopyTo(m);
                Assert.Equal("from the pc", Encoding.UTF8.GetString(m.ToArray()));
            }

            Assert.StartsWith("550", await raw.SendAsync("DELE /")); // the tree's root itself is never deleted
            Assert.StartsWith("550", await raw.SendAsync("RETR /missing.txt"));
        }
    }

    private static async Task<string> ListAsync(RawFtp raw)
    {
        var ep = await raw.PasvAsync();
        using var data = new TcpClient();
        await data.ConnectAsync(ep);
        var reply = await raw.SendAsync("LIST");
        Assert.StartsWith("150", reply);
        using var reader = new StreamReader(data.GetStream(), Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        var done = await raw.ReadAsync();
        Assert.StartsWith("226", done);
        return text;
    }

    private static async Task<byte[]> PasvDataAsync(RawFtp raw, string command)
    {
        var ep = await raw.PasvAsync();
        using var data = new TcpClient();
        await data.ConnectAsync(ep);
        var reply = await raw.SendAsync(command);
        Assert.StartsWith("150", reply);
        using var m = new MemoryStream();
        await data.GetStream().CopyToAsync(m);
        var done = await raw.ReadAsync();
        Assert.StartsWith("226", done);
        return m.ToArray();
    }

    private static async Task<bool> PasvStoreAsync(RawFtp raw, string command, byte[] bytes)
    {
        var ep = await raw.PasvAsync();
        using var data = new TcpClient();
        await data.ConnectAsync(ep);
        var reply = await raw.SendAsync(command);
        Assert.StartsWith("150", reply);
        await data.GetStream().WriteAsync(bytes);
        data.Close();
        var done = await raw.ReadAsync();
        return done.StartsWith("226");
    }
}
