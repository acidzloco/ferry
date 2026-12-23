using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class DeviceSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        public TempDir Dir { get; } = new();
        public SiteStore Store { get; }
        public FakeDialogs Dialogs { get; } = new();
        public SiteLeaseRegistry Leases { get; } = new();
        public int Connections;
        public DeviceSender Sender { get; }

        public World()
        {
            Store = new SiteStore(Dir.Combine("sites.json"), new InMemorySecretStore());
            Sender = new DeviceSender(Store, () =>
            {
                Interlocked.Increment(ref Connections);
                return new ConnectionViewModel(Store, Dialogs, () => new AppSettings { DefaultConflict = ConflictAction.Ask }, Leases);
            }, null, Dialogs);
        }

        public Site Save(LocalServer server, SiteKind kind = SiteKind.PC, string name = "Rig", string user = LocalServer.User) =>
            Store.Save(name, server.Profile() with { User = user }, kind: kind);

        public string File(string name, string text = "hello")
        {
            var path = Dir.Combine(Path.Combine("drop", name));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, text);
            return path;
        }

        public async Task IdleAsync() { foreach (var (_, q) in Sender.Queues) await q.WhenIdleAsync(Ct); }
        public TransferItem[] Items => [.. Sender.Queues.SelectMany(q => q.Queue.Snapshot())];

        public async ValueTask DisposeAsync()
        {
            await Sender.DisposeAsync();
            Dir.Dispose();
        }
    }

    /// <summary>A loopback port nobody listens on.</summary>
    private static int ClosedPort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task A_file_lands_in_the_Ferry_folder_and_no_browse_connection_stays_open()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        var r = await w.Sender.SendAsync(site.Id, [w.File("a.txt", "one")], Ct);
        Assert.Equal(new SendResult(true, null, 1), r);
        await w.IdleAsync();
        Assert.Equal("one", File.ReadAllText(server.Root.Combine(@"Ferry\a.txt")));
        r = await w.Sender.SendAsync(site.Id, [w.File("b.txt", "two")], Ct);
        Assert.True(r.Ok, r.Message);
        await w.IdleAsync();
        Assert.Equal("two", File.ReadAllText(server.Root.Combine(@"Ferry\b.txt")));
        Assert.Equal(1, w.Connections);
    }

    [Fact]
    public async Task Whole_trees_and_empty_folders_arrive_and_the_folder_can_be_changed()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        w.Store.UpdateDropFolder(site.Id, "/In/From PC");
        w.File(@"tree\one.txt", "1");
        w.File(@"tree\sub\two.txt", "2");
        Directory.CreateDirectory(w.Dir.Combine(@"drop\tree\empty"));
        Directory.CreateDirectory(w.Dir.Combine(@"drop\alone"));
        var r = await w.Sender.SendAsync(site.Id, [w.Dir.Combine(@"drop\tree"), w.Dir.Combine(@"drop\alone")], Ct);
        Assert.Equal(new SendResult(true, null, 2), r);
        await w.IdleAsync();
        Assert.Equal("1", File.ReadAllText(server.Root.Combine(@"In\From PC\tree\one.txt")));
        Assert.Equal("2", File.ReadAllText(server.Root.Combine(@"In\From PC\tree\sub\two.txt")));
        Assert.True(Directory.Exists(server.Root.Combine(@"In\From PC\tree\empty")));
        Assert.True(Directory.Exists(server.Root.Combine(@"In\From PC\alone")));
    }

    [Fact]
    public async Task Two_drops_at_once_share_one_connection_and_both_arrive()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        var both = await Task.WhenAll(w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct), w.Sender.SendAsync(site.Id, [w.File("b.txt")], Ct));
        Assert.All(both, r => Assert.True(r.Ok, r.Message));
        await w.IdleAsync();
        Assert.Equal(1, w.Connections);
        Assert.True(File.Exists(server.Root.Combine(@"Ferry\a.txt")) && File.Exists(server.Root.Combine(@"Ferry\b.txt")));
    }

    [Fact]
    public async Task Browse_is_left_alone()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        Directory.CreateDirectory(server.Root.Combine("music"));
        var browse = new BrowseViewModel(w.Store, w.Dialogs, new ManualTicker(), () => new AppSettings());
        await using var _c = browse.Connection;
        await browse.ConnectSiteAsync(site);
        await browse.Remote.NavigateAsync("/music");
        var queue = browse.Connection.Queue;
        Assert.True((await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct)).Ok);
        await w.IdleAsync();
        Assert.Equal("/music", browse.Remote.Path);
        Assert.Same(queue, browse.Connection.Queue);
        Assert.Empty(queue!.Snapshot());
        Assert.True(browse.Connection.IsBrowserAlive);
    }

    [Fact]
    public async Task An_existing_file_is_asked_about_and_Skip_keeps_it()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        Directory.CreateDirectory(server.Root.Combine("Ferry"));
        File.WriteAllText(server.Root.Combine(@"Ferry\a.txt"), "old");
        w.Dialogs.ConflictAnswer = (ConflictAction.Skip, false);
        var list = new QueueViewModel(new ManualTicker(), w.Dialogs);
        list.AttachSender(w.Sender);
        Assert.True((await w.Sender.SendAsync(site.Id, [w.File("a.txt", "new")], Ct)).Ok);
        await w.IdleAsync();
        Assert.Equal(1, list.ActiveCount); // closing Ferry now would drop it: it counts
        await list.TickAsync();
        Assert.Equal(["a.txt"], w.Dialogs.Conflicts);
        Assert.Equal("→ Rig", Assert.Single(list.Rows).Source);
        await w.IdleAsync();
        Assert.Equal("old", File.ReadAllText(server.Root.Combine(@"Ferry\a.txt")));
        Assert.Equal(TransferState.Skipped, Assert.Single(list.LiveItems()).State);
        Assert.Equal(site.Id, list.LiveItems()[0].Site);
    }

    [Theory]
    [InlineData(SiteKind.Phone, "Phone is not receiving files. On the phone: Settings → Share from this phone → Start.")]
    [InlineData(SiteKind.PC, "Phone is not answering. Start its Ferry server and try again.")]
    public async Task A_device_that_does_not_answer_says_what_to_do_and_queues_nothing(SiteKind kind, string message)
    {
        await using var w = new World();
        var site = w.Store.Save("Phone", new ConnectionProfile("127.0.0.1", ClosedPort(), Protocol.Ftp, "u"), kind: kind);
        Assert.Equal(new SendResult(false, message, 0), await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct));
        Assert.Empty(w.Sender.Queues);
    }

    [Fact]
    public async Task It_works_again_after_the_device_went_away_and_came_back()
    {
        var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        Assert.True((await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct)).Ok);
        await w.IdleAsync();
        var port = server.Port;
        await server.StopAsync();
        var r = await w.Sender.SendAsync(site.Id, [w.File("b.txt")], Ct);
        Assert.Equal(new SendResult(false, "Rig is not answering. Start its Ferry server and try again.", 0), r);
        await using var again = await LocalServer.StartAsync(port, server.Root);
        r = await w.Sender.SendAsync(site.Id, [w.File("b.txt")], Ct);
        Assert.True(r.Ok, r.Message);
        await w.IdleAsync();
        Assert.True(File.Exists(server.Root.Combine(@"Ferry\b.txt")));
        await server.DisposeAsync();
    }

    [Fact]
    public async Task A_wrong_password_shows_what_the_server_said()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server, user: "nobody");
        var r = await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct);
        Assert.False(r.Ok);
        Assert.DoesNotContain("not answering", r.Message);
        Assert.Equal(0, r.Files);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_made_names_the_folder_and_the_setting()
    {
        await using var server = await LocalServer.StartAsync();
        server.Users.AddOrUpdate(LocalServer.User, LocalServer.Pass, server.Root.Path, readOnly: true);
        await using var w = new World();
        var site = w.Save(server);
        var r = await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct);
        Assert.Equal(new SendResult(false, "Rig would not let Ferry make /Ferry. Change \"Dropped files go to\" in the site's settings.", 0), r);
        Assert.Empty(w.Items);
    }

    [Fact]
    public async Task A_folder_of_that_name_in_other_letters_is_used()
    {
        await using var server = await LocalServer.StartAsync();
        Directory.CreateDirectory(server.Root.Combine("ferry"));
        await using var w = new World();
        var r = await w.Sender.SendAsync(w.Save(server).Id, [w.File("a.txt")], Ct);
        Assert.True(r.Ok, r.Message);
        await w.IdleAsync();
        Assert.True(File.Exists(server.Root.Combine(@"ferry\a.txt")));
    }

    [Fact]
    public async Task A_device_deleted_meanwhile_is_not_made_again()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        var sending = w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct);
        w.Store.Delete(site.Id);
        var r = await sending;
        Assert.False(r.Ok);
        Assert.Empty(w.Store.Sites);
        Assert.Equal("This device is no longer saved.", (await w.Sender.SendAsync(site.Id, [w.File("a.txt")], Ct)).Message);
        for (var i = 0; i < 100 && w.Sender.Queues.Count > 0; i++) await Task.Delay(20, Ct);
        Assert.Empty(w.Sender.Queues);
    }

    [Fact]
    public async Task Scripts_and_programs_are_only_stored()
    {
        await using var server = await LocalServer.StartAsync();
        await using var w = new World();
        var site = w.Save(server);
        var proof = w.Dir.Combine("ran.txt");
        string[] names = ["x.bat", "x.ps1", "x.exe", "x.apk"];
        var r = await w.Sender.SendAsync(site.Id, [.. names.Select(n => w.File(n, $"echo ran > \"{proof}\""))], Ct);
        Assert.Equal(4, r.Files);
        await w.IdleAsync();
        Assert.All(names, n => Assert.Equal($"echo ran > \"{proof}\"", File.ReadAllText(server.Root.Combine(@"Ferry\" + n))));
        Assert.False(File.Exists(proof));
    }

    [Fact]
    public async Task A_ps5_without_push_gets_one_connection_at_a_time_through_its_lease()
    {
        await using var ps5 = await Ps5Fake.StartAsync();
        await using var w = new World();
        var site = w.Store.Save("PS5", ps5.Profile, kind: SiteKind.PS5);
        Directory.CreateDirectory(w.Dir.Combine(@"drop\game\data"));
        var r = await w.Sender.SendAsync(site.Id, [w.File("a.pkg", "pkg"), w.File(@"game\data\b.bin", "bin")[..^@"\data\b.bin".Length]], Ct);
        Assert.Equal(new SendResult(true, null, 2), r);
        await w.IdleAsync();
        Assert.Equal("pkg", File.ReadAllText(Path.Combine(ps5.Root, "data", "ferry", "a.pkg")));
        Assert.Equal("bin", File.ReadAllText(Path.Combine(ps5.Root, "data", "ferry", "game", "data", "b.bin")));
        Assert.Equal(1, ps5.MaxConcurrent);
        // The queue lets go of the connection just after its last file is done.
        for (var i = 0; i < 250 && w.Leases.Get(site.Id).Holder != null; i++) await Task.Delay(20, Ct);
        Assert.Null(w.Leases.Get(site.Id).Holder);
    }

    [Fact]
    public async Task A_ps5_with_push_gets_whole_files_in_its_staging_folder_even_when_it_is_off()
    {
        await using var w = new World();
        var staging = w.Dir.Combine("staging");
        var site = w.Store.Save("PS5", new ConnectionProfile("127.0.0.1", ClosedPort(), Protocol.Ftp, "u", MaxConnections: 1), kind: SiteKind.PS5);
        w.Store.UpdatePush(site.Id, staging, "/data/ferry", enabled: true, verifyReadBack: false);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "a.pkg"), "old");
        w.File(@"tree\sub\b.pkg", "b");
        w.Dialogs.ConflictAnswer = (ConflictAction.Rename, false);
        var r = await w.Sender.SendAsync(site.Id, [w.File("a.pkg", "new"), w.Dir.Combine(@"drop\tree")], Ct);
        Assert.Equal(new SendResult(true, null, 2), r);
        Assert.Equal(["a.pkg"], w.Dialogs.Conflicts);
        Assert.Equal("old", File.ReadAllText(Path.Combine(staging, "a.pkg")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(staging, "a (1).pkg")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(staging, "tree", "sub", "b.pkg")));
        Assert.Empty(Directory.EnumerateFiles(staging, "*.ferrypart", SearchOption.AllDirectories));
        Assert.Equal(0, w.Connections);
    }

    [Fact]
    public async Task The_drop_folder_is_kept_and_edited_with_the_site()
    {
        await using var w = new World();
        var site = w.Store.Save("Rig", new ConnectionProfile("192.168.1.31", 2121, Protocol.Ftp, "u"));
        Assert.Equal("/Ferry", site.DropFolder);
        var sites = new SitesViewModel(w.Store, w.Dialogs);
        w.Dialogs.SiteEditor = e => { e.DropFolder = "Inbox"; return true; };
        await sites.EditCommand.ExecuteAsync(sites.Sites[0]);
        Assert.False(w.Dialogs.LastEditor!.IsValid);
        Assert.Equal("/Ferry", w.Store.Sites[0].DropFolder);
        w.Dialogs.SiteEditor = e => { e.DropFolder = " /Inbox "; return true; };
        await sites.EditCommand.ExecuteAsync(sites.Sites[0]);
        Assert.Equal("/Inbox", w.Store.Sites[0].DropFolder);
        w.Store.Save("Rig 2", site.ProfileWithoutSecret, id: site.Id);
        Assert.Equal("/Inbox", new SiteStore(w.Dir.Combine("sites.json"), new InMemorySecretStore()).Sites[0].DropFolder);
    }
}
