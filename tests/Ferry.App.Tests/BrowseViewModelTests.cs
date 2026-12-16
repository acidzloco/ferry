using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class BrowseViewModelTests
{
    private static BrowseViewModel NewBrowse(TempDir dir, FakeDialogs? dialogs = null) =>
        new(new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore()), dialogs ?? new FakeDialogs(), new ManualTicker(), () => new AppSettings());

    private static async Task QuickConnectAsync(BrowseViewModel b, LocalServer server)
    {
        b.Host = "127.0.0.1";
        b.Port = server.Port;
        b.User = LocalServer.User;
        b.Password = LocalServer.Pass;
        await b.QuickConnectCommand.ExecuteAsync(null);
        Assert.True(b.Connection.IsConnected, b.Error);
    }

    [Fact]
    public async Task Quick_connect_opens_remote_root_and_attaches_queue()
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllText(Path.Combine(server.Root.Path, "hi.txt"), "x");
        using var dir = new TempDir();
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        Assert.Equal("/", b.Remote.Path);
        Assert.Contains(b.Remote.Entries, e => e.Name == "hi.txt");

        await b.DisconnectCommand.ExecuteAsync(null);
        Assert.False(b.Connection.IsConnected);
        Assert.Empty(b.Remote.Entries);
    }

    [Fact]
    public async Task Upload_selection_files_and_folder()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var src = dir.Combine("src");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(src, "b.txt"), "bb");
        File.WriteAllText(Path.Combine(src, "sub", "c.txt"), "ccc");
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        await b.Local.NavigateAsync(src);
        foreach (var e in b.Local.Entries) b.Local.Selected.Add(e);

        await b.UploadCommand.ExecuteAsync(null);
        await b.PendingRefresh!;

        Assert.Equal("a", File.ReadAllText(Path.Combine(server.Root.Path, "a.txt")));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(server.Root.Path, "b.txt")));
        Assert.Equal("ccc", File.ReadAllText(Path.Combine(server.Root.Path, "sub", "c.txt")));
        Assert.Equal(["sub", "a.txt", "b.txt"], b.Remote.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Download_selection_into_local_folder()
    {
        await using var server = await LocalServer.StartAsync();
        Directory.CreateDirectory(Path.Combine(server.Root.Path, "d"));
        File.WriteAllText(Path.Combine(server.Root.Path, "x.bin"), "xx");
        File.WriteAllText(Path.Combine(server.Root.Path, "d", "y.bin"), "yyy");
        using var dir = new TempDir();
        var target = dir.Combine("target");
        Directory.CreateDirectory(target);
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        await b.Local.NavigateAsync(target);
        foreach (var e in b.Remote.Entries) b.Remote.Selected.Add(e);

        await b.DownloadCommand.ExecuteAsync(null);
        await b.PendingRefresh!;

        Assert.Equal("xx", File.ReadAllText(Path.Combine(target, "x.bin")));
        Assert.Equal("yyy", File.ReadAllText(Path.Combine(target, "d", "y.bin")));
        Assert.Equal(["d", "x.bin"], b.Local.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Send_and_Get_on_a_row_transfer_just_that_file()
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllText(Path.Combine(server.Root.Path, "r.bin"), "rr");
        using var dir = new TempDir();
        var src = Directory.CreateDirectory(dir.Combine("src")).FullName;
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(src, "b.txt"), "b");
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        await b.Local.NavigateAsync(src);

        await b.Local.QuickActionCommand.ExecuteAsync(b.Local.Entries.Single(e => e.Name == "a.txt"));
        await b.PendingRefresh!;
        Assert.Equal("a", File.ReadAllText(Path.Combine(server.Root.Path, "a.txt")));
        Assert.False(File.Exists(Path.Combine(server.Root.Path, "b.txt")));

        Assert.Equal("Get", b.Remote.QuickActionText(b.Remote.Entries.Single(e => e.Name == "r.bin")));
        await b.Remote.QuickActionCommand.ExecuteAsync(b.Remote.Entries.Single(e => e.Name == "r.bin"));
        await b.PendingRefresh!;
        Assert.Equal("rr", File.ReadAllText(Path.Combine(src, "r.bin")));
    }

    [Fact]
    public void Protocol_change_sets_default_port_unless_typed()
    {
        using var dir = new TempDir();
        var b = NewBrowse(dir);
        Assert.Equal(21, b.Port);
        b.Protocol = Protocol.Sftp;
        Assert.Equal(22, b.Port);
        b.Protocol = Protocol.FtpsImplicit;
        Assert.Equal(990, b.Port);
        b.Port = 2121;
        b.Protocol = Protocol.Ftp;
        Assert.Equal(2121, b.Port);
    }

    [Fact]
    public async Task Upload_without_connection_shows_error()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("a.txt"), "a");
        var b = NewBrowse(dir);
        await b.Local.NavigateAsync(dir.Path);
        b.Local.Selected.Add(b.Local.Entries.First());
        await b.UploadCommand.ExecuteAsync(null);
        Assert.Equal("Connect to a server first", b.Error);
        Assert.Null(b.PendingRefresh);
    }

    [Fact]
    public async Task Download_into_this_pc_shows_error()
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllText(Path.Combine(server.Root.Path, "x.bin"), "xx");
        using var dir = new TempDir();
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        await b.Local.NavigateAsync("");
        b.Remote.Selected.Add(b.Remote.Entries.Single());
        await b.DownloadCommand.ExecuteAsync(null);
        Assert.Equal("Open a folder on this PC first", b.Error);
    }

    [Fact]
    public async Task Quick_connect_failure_shows_error()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var b = NewBrowse(dir);
        b.Host = "127.0.0.1";
        b.Port = server.Port;
        b.User = LocalServer.User;
        b.Password = "salah";
        await b.QuickConnectCommand.ExecuteAsync(null);
        Assert.False(b.Connection.IsConnected);
        Assert.NotNull(b.Error);
    }

    [Fact]
    public async Task Port_out_of_range_is_an_error_not_a_crash()
    {
        using var dir = new TempDir();
        var b = NewBrowse(dir);
        b.Host = "127.0.0.1";
        b.Port = 99999;
        await b.QuickConnectCommand.ExecuteAsync(null);
        Assert.Equal("Port must be between 1 and 65535", b.Error);
        Assert.False(b.Connection.IsConnected);
    }

    [Theory]
    [InlineData(@"..\evil.txt")]
    [InlineData(@"C:\evil.txt")]
    [InlineData("..")]
    public async Task Download_refuses_names_that_leave_the_target_folder(string name)
    {
        await using var server = await LocalServer.StartAsync();
        File.WriteAllText(Path.Combine(server.Root.Path, "a.txt"), "a");
        using var dir = new TempDir();
        var target = dir.Combine("target");
        Directory.CreateDirectory(target);
        var b = NewBrowse(dir);
        await using var _c = b.Connection;
        await QuickConnectAsync(b, server);
        await b.DownloadEntriesAsync([new FileEntryViewModel(name, "/a.txt", false, 1, null)], target);
        Assert.Contains("unsafe", b.Error);
        Assert.Empty(b.Connection.Queue!.Snapshot());
    }

    [Fact]
    public async Task Pending_refresh_ends_when_disconnected_mid_batch()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var files = Enumerable.Range(0, 30).Select(i => { var p = dir.Combine($"f{i}.bin"); File.WriteAllBytes(p, new byte[200_000]); return p; }).ToList();
        var b = NewBrowse(dir);
        await QuickConnectAsync(b, server);
        await b.UploadPathsAsync(files, "/");
        await b.DisconnectCommand.ExecuteAsync(null);
        await b.PendingRefresh!.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }
}
