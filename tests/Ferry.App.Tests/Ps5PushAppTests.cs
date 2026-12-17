using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class Ps5PushAppTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A PS5 site in a store, Browse's connection to it, and optionally a push service on the same lease.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public Ps5Fake Fake = null!;
        public readonly TempDir Dir = new();
        public readonly FakeTimeProvider Time = new();
        public readonly SiteLeaseRegistry Leases = new();
        public SiteStore Sites = null!;
        public Site Site = null!;
        public ConnectionViewModel Conn = null!;
        public PushService? Push;
        public PushRecord? Record;
        public string Staging => Dir.Combine("staging");

        public static async Task<Rig> StartAsync(SiteKind kind = SiteKind.PS5)
        {
            var r = new Rig { Fake = await Ps5Fake.StartAsync() };
            r.Sites = new SiteStore(r.Dir.Combine("sites.json"), new InMemorySecretStore());
            r.Site = r.Sites.Save("PS5", r.Fake.Profile, kind: kind);
            r.Conn = new ConnectionViewModel(r.Sites, new FakeDialogs(), () => new AppSettings(), r.Leases, r.Time);
            Assert.True(await r.Conn.ConnectAsync(r.Fake.Profile, r.Site.Id, Ct));
            return r;
        }

        public void StartPush()
        {
            Directory.CreateDirectory(Staging);
            Record = PushRecord.Load(Dir.Combine("push.json"));
            Push = new PushService(Site with { StagingFolder = Staging, PushEnabled = true }, Fake.Profile, Leases.Get(Site.Id), Record,
                new StagingScanner(Staging, Record, Time), Time, p => RemoteFactory.Create(p, Ps5Fake.NoTrust),
                (host, port, ct) => Ps5Preflight.CheckAsync(host, port, new FakeTimeProvider(), ct));
            Push.Start();
        }

        public bool Sent(string rel) => Record?.Get(rel)?.Mark == PushMark.Sent;

        public async Task UntilAsync(Func<bool> done, string what)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException(what);
                Time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(20, Ct);
            }
        }

        public static async Task EventuallyAsync(Func<bool> done, string what)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException(what);
                await Task.Delay(10, Ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Bounded, so a release that never happens fails by name instead of hanging the run.
            await Step("browse", Conn.DisposeAsync);
            if (Push != null) await Step("push", Push.DisposeAsync);
            await Step("fake", Fake.DisposeAsync);
            Dir.Dispose();
        }

        private static async Task Step(string what, Func<ValueTask> dispose)
        {
            try { await dispose().AsTask().WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (TimeoutException) { throw new TimeoutException($"disposing {what} hung"); }
        }
    }

    [Fact]
    public async Task Push_browse_and_retry_never_open_two_connections()
    {
        await using var r = await Rig.StartAsync();
        r.StartPush();
        r.Fake.DropAfter(1_000_000);
        File.WriteAllBytes(Path.Combine(r.Staging, "big.bin"), RandomNumberGenerator.GetBytes(8_000_000));
        var listings = new List<Task>();
        var sw = Stopwatch.StartNew();
        while (!r.Sent("big.bin"))
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("push never finished");
            listings.Add(r.Conn.UseBrowserAsync(x => x.ListAsync("/", Ct)));
            r.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(200, Ct);
        }
        await Task.WhenAll(listings).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(2, r.Push!.Queue.Snapshot().Single().Attempts);
        Assert.True(listings.Count > 3);
        Assert.Equal(1, r.Fake.MaxConcurrent);
    }

    [Fact]
    public async Task Browse_during_a_push_shows_busy_then_lists()
    {
        await using var r = await Rig.StartAsync();
        r.StartPush();
        r.Fake.PauseAfter(2_000_000);
        File.WriteAllBytes(Path.Combine(r.Staging, "big.bin"), RandomNumberGenerator.GetBytes(20_000_000));
        await r.UntilAsync(() => r.Fake.DataPaused, "push mid-file");

        var listing = r.Conn.UseBrowserAsync(x => x.ListAsync("/", Ct));
        await Rig.EventuallyAsync(() => r.Conn.BusyStatus != null, "busy status");
        Assert.Matches(@"^PS5 busy: pushing big\.bin \(\d+%\)$", r.Conn.BusyStatus!);
        // The line follows the push's progress (it can first read 0% before the upload's first report).
        static int Percent(string? text) =>
            text != null && Regex.Match(text, @"\((\d+)%\)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : -1;
        await Rig.EventuallyAsync(() => Percent(r.Conn.BusyStatus) is >= 1 and <= 99, "busy status shows progress");
        Assert.Null(r.Conn.Error); // a status, not an error
        Assert.False(listing.IsCompleted);

        r.Fake.ReleaseData();
        var list = await listing.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Contains(list, e => e.Name == "data");
        Assert.Null(r.Conn.BusyStatus);
        Assert.True(r.Sent("big.bin"));
        Assert.Equal(1, r.Fake.MaxConcurrent);
    }

    [Fact]
    public async Task Disconnect_while_waiting_for_a_busy_ps5_returns_at_once()
    {
        await using var r = await Rig.StartAsync();
        r.StartPush();
        r.Fake.PauseAfter(2_000_000);
        File.WriteAllBytes(Path.Combine(r.Staging, "big.bin"), RandomNumberGenerator.GetBytes(20_000_000));
        await r.UntilAsync(() => r.Fake.DataPaused, "push mid-file");
        var listing = r.Conn.UseBrowserAsync(x => x.ListAsync("/", Ct));
        await Rig.EventuallyAsync(() => r.Conn.BusyStatus != null, "busy status");

        await r.Conn.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct); // the push still has the PS5
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listing.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Null(r.Conn.BusyStatus);
        Assert.StartsWith("pushing big.bin", r.Leases.Get(r.Site.Id).Holder?.What);
        r.Fake.ReleaseData();
        await r.UntilAsync(() => r.Sent("big.bin"), "push finishes");
    }

    [Fact]
    public async Task A_connect_waiting_for_a_busy_ps5_can_be_abandoned()
    {
        await using var r = await Rig.StartAsync();
        r.StartPush();
        r.Fake.PauseAfter(2_000_000);
        File.WriteAllBytes(Path.Combine(r.Staging, "big.bin"), RandomNumberGenerator.GetBytes(20_000_000));
        await r.UntilAsync(() => r.Fake.DataPaused, "push mid-file");

        var connecting = r.Conn.ConnectAsync(r.Fake.Profile, r.Site.Id, Ct); // e.g. Files on the PS5 card again
        await Rig.EventuallyAsync(() => r.Conn.BusyStatus != null, "waiting for the PS5");
        await r.Conn.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct); // the owner changes their mind
        Assert.False(await connecting.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.False(r.Conn.IsConnected);
        Assert.Null(r.Conn.Error);
        Assert.Null(r.Conn.BusyStatus);

        r.Fake.ReleaseData();
        await r.UntilAsync(() => r.Sent("big.bin"), "push finishes");
        Assert.Equal(1, r.Fake.MaxConcurrent);
    }

    [Fact]
    public async Task Browse_releases_the_ps5_after_10_s_idle()
    {
        await using var r = await Rig.StartAsync();
        var lease = r.Leases.Get(r.Site.Id);
        Assert.Equal(1, r.Fake.Current);
        Assert.Equal("browsing", lease.Holder?.What);
        r.Time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(150, Ct);
        Assert.Equal(1, r.Fake.Current);
        r.Time.Advance(TimeSpan.FromSeconds(0.1));
        await Rig.EventuallyAsync(() => r.Fake.Current == 0 && lease.Holder == null, "idle release");
        Assert.True(r.Conn.IsConnected); // still "connected" for the owner; the socket comes back on the next use

        var list = await r.Conn.UseBrowserAsync(x => x.ListAsync("/", Ct));
        Assert.NotNull(list);
        Assert.Equal(1, r.Fake.Current);
        Assert.Equal(2, r.Fake.Accepted);
    }

    [Fact]
    public async Task Browse_queue_waits_for_the_lease_and_lets_idle_browse_go_at_once()
    {
        await using var r = await Rig.StartAsync();
        var file = r.Dir.Combine("up.bin");
        File.WriteAllBytes(file, new byte[50_000]);
        var item = r.Conn.Queue!.EnqueueUpload(file, "/up.bin");
        await Rig.EventuallyAsync(() => item.State == Ferry.Core.Transfer.TransferState.Completed, "upload without waiting 10 s of idle");
        Assert.Equal(1, r.Fake.MaxConcurrent);
        await Rig.EventuallyAsync(() => r.Leases.Get(r.Site.Id).Holder == null, "lease given back");
    }

    [Fact]
    public async Task Folder_upload_and_download_use_the_one_connection()
    {
        await using var fake = await Ps5Fake.StartAsync();
        using var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = sites.Save("PS5", fake.Profile, kind: SiteKind.PS5);
        var browse = new BrowseViewModel(sites, new FakeDialogs(), new ManualTicker(), () => new AppSettings(), new SiteLeaseRegistry(),
            new ImmediateDispatcher());
        await using var _ = browse.Connection;
        Assert.True(await browse.Connection.ConnectAsync(fake.Profile, site.Id, Ct)); // Browse now holds the PS5
        var src = dir.Combine("game");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllBytes(Path.Combine(src, "a.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(src, "sub", "b.bin"), new byte[2000]);

        await browse.UploadPathsAsync([src], "/").WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Null(browse.Error);
        var q = browse.Connection.Queue!;
        await Rig.EventuallyAsync(() => q.Snapshot().Count == 2 && q.Snapshot().All(i => i.State == Ferry.Core.Transfer.TransferState.Completed), "uploaded");
        Assert.Equal(2000, new FileInfo(Path.Combine(fake.Root, "game", "sub", "b.bin")).Length);

        var back = dir.Combine("back");
        Directory.CreateDirectory(back);
        await browse.DownloadEntriesAsync([new FileEntryViewModel("game", "/game", true, 0, null)], back).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Null(browse.Error);
        await Rig.EventuallyAsync(() => q.Snapshot().Count == 4 && q.Snapshot().All(i => i.State == Ferry.Core.Transfer.TransferState.Completed), "downloaded");
        Assert.Equal(2000, new FileInfo(Path.Combine(back, "game", "sub", "b.bin")).Length);
        Assert.Equal(1, fake.MaxConcurrent);
    }

    [Fact]
    public async Task Pc_site_browse_keeps_its_connection()
    {
        await using var r = await Rig.StartAsync(SiteKind.PC);
        r.Time.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(200, Ct);
        Assert.Equal(1, r.Fake.Current);
        Assert.Null(r.Leases.Get(r.Site.Id).Holder);
        Assert.NotNull(await r.Conn.UseBrowserAsync(x => x.ListAsync("/", Ct)));
        Assert.Equal(1, r.Fake.Accepted);
    }

    [Fact]
    public async Task Changing_the_staging_folder_restarts_the_service()
    {
        using var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var site = sites.Save("PS5", new ConnectionProfile("127.0.0.1", 1, Protocol.Ftp, "anonymous", null, MaxConnections: 1), kind: SiteKind.PS5);
        sites.UpdatePush(site.Id, dir.Combine("a"), "/data/ferry", enabled: true, verifyReadBack: false);
        await using var hub = new PushHub(sites, new SiteLeaseRegistry(), new AppPaths(dir.Combine("appdata")), sites.Resolve, new FakeTimeProvider());
        var first = Assert.Single(hub.Services);
        Assert.Equal(dir.Combine("a"), first.Site.StagingFolder);

        sites.UpdatePush(site.Id, dir.Combine("b"), "/data/ferry", enabled: true, verifyReadBack: false);
        await Rig.EventuallyAsync(() => hub.Services.Count == 1 && hub.Services[0].Site.StagingFolder == dir.Combine("b"), "recreated");
        var second = hub.Services[0];
        Assert.NotSame(first, second);

        sites.UpdatePush(site.Id, dir.Combine("b"), "/data/ferry", enabled: false, verifyReadBack: false);
        await Rig.EventuallyAsync(() => hub.Services[0].Status == PushStatus.Off, "turned off in place");
        Assert.Same(second, hub.Services[0]);

        sites.Delete(site.Id);
        await Rig.EventuallyAsync(() => hub.Services.Count == 0, "removed with the site");
    }

    [Fact]
    public void Ps5_editor_defaults_and_validation()
    {
        var e = SiteEditorViewModel.Ps5();
        Assert.Equal(@"C:\FerryStaging\PS5", e.StagingFolder);
        Assert.Equal("/data/ferry", e.PushTarget);
        Assert.False(e.PushEnabled);
        Assert.False(e.PushVerifyReadBack);
        Assert.True(e.IsPs5);
        e.Name = "PS5 Ruang Tamu";
        Assert.Equal(@"C:\FerryStaging\PS5 Ruang Tamu", e.StagingFolder); // follows the name while untouched
        e.StagingFolder = @"D:\Mine";
        e.Name = "Lain";
        Assert.Equal(@"D:\Mine", e.StagingFolder);

        e.Host = "192.168.1.5";
        Assert.True(e.IsValid);
        e.PushTarget = "data/ferry";
        Assert.False(e.IsValid);
        e.PushTarget = "/data/ferry";
        e.StagingFolder = " ";
        Assert.False(e.IsValid);

        var pc = SiteEditorViewModel.New();
        pc.Name = "Rig";
        pc.Host = "192.168.1.20";
        pc.PushTarget = "bad";
        Assert.False(pc.IsPs5);
        Assert.True(pc.IsValid); // push fields don't apply to other kinds
    }

    [Fact]
    public async Task Saving_a_ps5_site_creates_its_staging_folder_and_keeps_push_settings()
    {
        using var dir = new TempDir();
        var sites = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs
        {
            SiteEditor = e =>
            {
                e.Host = "192.168.1.5";
                e.StagingFolder = dir.Combine("staging", "PS5");
                e.PushTarget = "/data/games";
                e.PushEnabled = true;
                return true;
            },
        };
        var vm = new SitesViewModel(sites, dialogs);
        await vm.AddPs5Command.ExecuteAsync(null);
        var s = Assert.Single(sites.Sites);
        Assert.True(Directory.Exists(dir.Combine("staging", "PS5")));
        Assert.Equal((dir.Combine("staging", "PS5"), "/data/games", true, false), (s.StagingFolder, s.PushTarget, s.PushEnabled, s.PushVerifyReadBack));

        dialogs.SiteEditor = e => { e.PushVerifyReadBack = true; return true; }; // the editor opens with the saved values
        await vm.EditCommand.ExecuteAsync(vm.Sites[0]);
        s = Assert.Single(sites.Sites);
        Assert.Equal((dir.Combine("staging", "PS5"), "/data/games", true, true), (s.StagingFolder, s.PushTarget, s.PushEnabled, s.PushVerifyReadBack));
    }
}
