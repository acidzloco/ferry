using System.Net;
using Ferry.App.Map;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.App.Tests;

public class MapViewModelTests
{
    private sealed class World
    {
        public List<Site> Sites { get; } = [];
        public List<LiveTransfer> Live { get; } = [];
        public List<SessionInfo> Sessions { get; } = [];
        public ManualTicker Ticker { get; } = new();
        public Dictionary<Guid, Presence> Alive { get; } = [];
        public MapViewModel Map { get; }
        public Site Rig { get; }

        public World(bool phone = false)
        {
            Rig = Add("Rig", "192.168.1.31");
            Map = new MapViewModel("FERRY-PC", phone, () => Sites, () => Live, () => Sessions, id => Alive.GetValueOrDefault(id), Ticker);
        }

        public Site Add(string name, string host, SiteKind kind = SiteKind.PC)
        {
            var s = new Site(Guid.NewGuid(), name, new ConnectionProfile(host, 2121, Protocol.Ftp, "u"), null, null, null) { Kind = kind };
            Sites.Add(s);
            return s;
        }

        public LiveTransfer Run(Guid? site, long done = 25, long total = 100, bool upload = true, TransferState state = TransferState.Running, double speed = 1000)
        {
            var t = new LiveTransfer(site, Guid.NewGuid(), "a.bin", upload, state, total, done, speed);
            Live.Add(t);
            return t;
        }

        public MapScene Tick() { Ticker.Fire(); return Map.Scene; }
    }

    [Fact]
    public void A_running_file_is_a_ferry_at_its_real_percentage()
    {
        var w = new World();
        var up = w.Run(w.Rig.Id);
        var down = w.Run(w.Rig.Id, upload: false);
        var scene = w.Tick();
        var ferry = scene.Ferries.Single(f => f.Id == up.Id);
        Assert.Equal((Guid.Empty, w.Rig.Id, 0.25, "a.bin"), (ferry.From, ferry.To, ferry.Progress!.Value, ferry.Label));
        ferry = scene.Ferries.Single(f => f.Id == down.Id);
        Assert.Equal((w.Rig.Id, Guid.Empty), (ferry.From, ferry.To));
        Assert.Equal("2.0 KB/s", w.Map.Headline);
        Assert.Equal("2 ferries in transit", w.Map.SubLine);
    }

    [Fact]
    public void No_work_is_calm_and_only_running_files_sail()
    {
        var w = new World();
        w.Tick();
        Assert.Equal(("Calm", "Nothing in transit"), (w.Map.Headline, w.Map.SubLine));
        foreach (var s in new[] { TransferState.Queued, TransferState.Paused, TransferState.NeedsDecision, TransferState.Failed, TransferState.Completed })
            w.Run(w.Rig.Id, state: s, speed: 0);
        Assert.Empty(w.Tick().Ferries);
        var a = w.Map.ActivityOf(w.Rig.Id);
        Assert.Equal((0, 3, 1), (a.Running, a.Waiting, a.Failed));
        Assert.Equal("3 waiting · 1 failed", a.Text);
    }

    [Fact]
    public void An_unknown_size_has_no_percentage()
    {
        var w = new World();
        w.Run(w.Rig.Id, done: 10, total: 0);
        Assert.Null(Assert.Single(w.Tick().Ferries).Progress);
        Assert.Null(w.Map.ActivityOf(w.Rig.Id).Progress);
    }

    [Fact]
    public void Only_a_completed_file_arrives()
    {
        var w = new World();
        var (ok, bad) = (w.Run(w.Rig.Id), w.Run(w.Rig.Id));
        w.Tick();
        w.Live.Clear();
        w.Live.Add(ok with { State = TransferState.Completed });
        w.Live.Add(bad with { State = TransferState.Failed });
        var scene = w.Tick();
        Assert.Empty(scene.Ferries);
        Assert.Equal([ok.Id], scene.Arrived!);
        Assert.Empty(w.Tick().Arrived!); // once
    }

    [Fact]
    public void A_transfer_on_this_server_belongs_to_the_site_with_that_address()
    {
        var w = new World();
        SessionInfo Session(string ip, string? what) => new(Guid.NewGuid(), new IPEndPoint(IPAddress.Parse(ip), 5000), "u", true, what, DateTimeOffset.UtcNow);
        w.Sessions.Add(Session("192.168.1.31", "⬆ /a.bin"));
        w.Sessions.Add(Session("::ffff:192.168.1.31", "⬇ /b.bin"));
        w.Sessions.Add(Session("192.168.1.99", "⬆ /c.bin"));
        w.Sessions.Add(Session("192.168.1.31", null));
        var scene = w.Tick();
        Assert.Equal(2, scene.Ferries.Count);
        Assert.All(scene.Ferries, f => Assert.Null(f.Progress));
        Assert.Equal((w.Rig.Id, Guid.Empty), scene.Ferries.Where(f => f.Label == "receiving").Select(f => (f.From, f.To)).Single());
        Assert.Equal((Guid.Empty, w.Rig.Id), scene.Ferries.Where(f => f.Label == "sending").Select(f => (f.From, f.To)).Single());
        Assert.Equal("Under way", w.Map.Headline);
        Assert.True(w.Map.HasSessionFrom(w.Rig));
    }

    [Fact]
    public void A_quick_connect_transfer_has_speed_but_no_ferry()
    {
        var w = new World();
        w.Run(null);
        Assert.Empty(w.Tick().Ferries);
        Assert.Equal("1000 B/s", w.Map.Headline);
        Assert.Equal("1 transfer to an unsaved device", w.Map.SubLine);
    }

    [Fact]
    public void A_site_deleted_mid_transfer_takes_its_port_and_ferry_away()
    {
        var w = new World();
        w.Run(w.Rig.Id);
        Assert.Equal(2, w.Tick().Ports.Count);
        w.Sites.Clear();
        var scene = w.Tick();
        Assert.Empty(scene.Ferries);
        Assert.Equal(Guid.Empty, Assert.Single(scene.Ports).Id);
        Assert.Equal(0, w.Map.ActivityOf(w.Rig.Id).Running);
    }

    [Fact]
    public void Ports_show_who_is_alive_and_the_thirteenth_device_is_not_on_the_map()
    {
        var w = new World();
        for (var i = 0; i < 14; i++) w.Add($"D{i}", $"192.168.2.{i}", SiteKind.Phone);
        w.Alive[w.Rig.Id] = Presence.Connected;
        var scene = w.Tick();
        Assert.Equal(12, scene.Ports.Count);
        Assert.True(scene.Ports.Single(p => p.Id == w.Rig.Id).IsOnline);
        Assert.Equal("Labuan", scene.Ports.Single(p => p.Id == w.Rig.Id).Place);
        Assert.False(scene.Ports.First(p => p.Look == DeviceLook.Phone).IsOnline);
        w.Run(w.Sites[^1].Id);
        Assert.Empty(w.Tick().Ferries); // no port to sail to
        Assert.Equal(1, w.Map.ActivityOf(w.Sites[^1].Id).Running);
    }

    [Fact]
    public void Nothing_is_raised_when_nothing_changed()
    {
        var w = new World();
        w.Tick();
        var raised = 0;
        w.Map.PropertyChanged += (_, _) => raised++;
        w.Tick();
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Six_files_on_one_route_show_three_and_a_count()
    {
        var w = new World();
        for (var i = 0; i < 6; i++) w.Run(w.Rig.Id);
        var scene = w.Tick();
        Assert.Equal(3, scene.Ferries.Count);
        Assert.Equal(3, Assert.Single(scene.More).Count);
        Assert.Equal("6 ferries in transit", w.Map.SubLine);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task The_browse_queue_reports_its_site()
    {
        await using var server = await LocalServer.StartAsync();
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = store.Save("Rig", server.Profile());
        var browse = new BrowseViewModel(store, new FakeDialogs(), new ManualTicker(), () => new AppSettings());
        await browse.ConnectSiteAsync(site);
        File.WriteAllText(dir.Combine("a.txt"), "hello");
        await browse.UploadPathsAsync([dir.Combine("a.txt")], "/");
        await browse.Connection.Queue!.WhenIdleAsync(TestContext.Current.CancellationToken);
        var live = Assert.Single(browse.Queue.LiveItems());
        Assert.Equal((site.Id, "a.txt", true, TransferState.Completed, 5L), (live.Site!.Value, live.Name, live.Upload, live.State, live.Done));
        await browse.Connection.DisconnectAsync();
        Assert.Empty(browse.Queue.LiveItems());
    }
}
