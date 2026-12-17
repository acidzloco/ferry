using System.Diagnostics;
using System.Security.Cryptography;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class Ps5PushUiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ferry's main view models with a push hub, and a PS5 site pointing at the fake.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public Ps5Fake Fake = null!;
        public readonly TempDir Dir = new();
        public readonly FakeTimeProvider Time = new();
        public readonly FakeDialogs Dialogs = new();
        public readonly FakeLauncher Launcher = new();
        public SiteStore Sites = null!;
        public PushHub Hub = null!;
        public MainViewModel Main = null!;
        public Site Site = null!;
        public string Staging => Dir.Combine("staging");
        public OverviewViewModel Overview => Main.Overview!;
        public DeviceCardViewModel Card => Overview.Devices.Single(d => d.Name == "PS5");
        public QueueViewModel Queue => Main.Browse!.Queue;
        public PushService Service => Hub.For(Site.Id)!;

        public static async Task<Rig> StartAsync(bool pushOn = true, Action<Ps5Fake>? before = null)
        {
            var r = new Rig { Fake = await Ps5Fake.StartAsync() };
            before?.Invoke(r.Fake);
            var paths = new AppPaths(r.Dir.Combine("appdata"));
            r.Sites = new SiteStore(paths.Sites, new InMemorySecretStore());
            r.Site = r.Sites.Save("PS5", r.Fake.Profile, kind: SiteKind.PS5);
            Directory.CreateDirectory(r.Staging);
            r.Sites.UpdatePush(r.Site.Id, r.Staging, Site.DefaultPushTarget, pushOn, verifyReadBack: false);
            var leases = new SiteLeaseRegistry();
            r.Hub = new PushHub(r.Sites, leases, paths, r.Sites.Resolve, r.Time,
                remoteFactory: p => RemoteFactory.Create(p, Ps5Fake.NoTrust),
                preflight: (host, port, ct) => Ps5Preflight.CheckAsync(host, port, new FakeTimeProvider(), ct));
            r.Hub.Log += r.Logs.Enqueue;
            var users = new UserStore(paths.Users);
            var ui = new ImmediateDispatcher();
            r.Main = new MainViewModel(
                new BrowseViewModel(r.Sites, r.Dialogs, new ManualTicker(), () => new AppSettings(), leases, ui, r.Hub),
                new ServerViewModel(paths, () => new AppSettings(), _ => { }, users, ui, r.Dialogs),
                new SitesViewModel(r.Sites, r.Dialogs),
                new SettingsViewModel(() => new AppSettings(), _ => { }, _ => { }),
                overview: m => new OverviewViewModel(m, r.Launcher,
                    new MachineInfo("RIG", "Windows 11", "GPU", null, "192.168.1.122"), ui),
                push: r.Hub);
            return r;
        }

        public string Put(string rel, int size)
        {
            var p = Path.Combine(Staging, rel);
            File.WriteAllBytes(p, RandomNumberGenerator.GetBytes(size));
            return p;
        }

        public PushMark? Mark(string rel) => PushRecord.Load(Path.Combine(Dir.Path, "appdata", "push", $"{Site.Id}.json")).Get(rel)?.Mark;

        /// <summary>Advances the fake clock in steps until the condition holds (real-time cap 60 s).</summary>
        public async Task UntilAsync(Func<bool> done, string what)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"{what} — {State()}");
                Time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(20, Ct);
            }
        }

        /// <summary>What the push looked like when a wait timed out (names, states, errors; no contents).</summary>
        public string State()
        {
            var service = Hub.For(Site.Id);
            if (service == null) return "no service";
            var items = string.Join("; ", service.Queue.Snapshot().Select(i => $"{i.Name}={i.State} a{i.Attempts} {i.Error}"));
            return $"line '{Card.PushLine}', status {service.Status}, items [{items}], fake current {Fake.Current} accepted {Fake.Accepted}, log [{string.Join(" | ", Logs)}]";
        }

        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Logs = new();

        public async ValueTask DisposeAsync()
        {
            await Main.Browse!.Connection.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            await Hub.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            await Fake.DisposeAsync();
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task Card_shows_each_push_state_text()
    {
        await using var r = await Rig.StartAsync(pushOn: false);
        Assert.True(r.Card.HasPush);
        Assert.Equal("Push off", r.Card.PushLine);
        Assert.False(r.Card.PushOn);

        r.Card.PushOn = true;
        await r.UntilAsync(() => r.Card.PushLine == "All sent", "all sent");

        r.Put("a.pkg", 300_000);
        await r.UntilAsync(() => r.Mark("a.pkg") == PushMark.Sent, "sent");
        await r.UntilAsync(() => r.Card.PushLine == "All sent", "all sent again");

        r.Fake.Offline = true;
        r.Put("b.pkg", 1000);
        await r.UntilAsync(() => r.Card.PushLine == "PS5 offline — 1 waiting", "offline line");
        r.Fake.Offline = false;
        await r.UntilAsync(() => r.Mark("b.pkg") == PushMark.Sent, "back online");
    }

    [Fact]
    public async Task Card_toggle_turns_push_on_and_off()
    {
        await using var r = await Rig.StartAsync(pushOn: false);
        r.Card.PushOn = true;
        await r.UntilAsync(() => r.Service.Status != PushStatus.Off, "on");
        Assert.True(r.Sites.Sites.Single().PushEnabled); // kept for the next start

        r.Card.PushOn = false;
        await r.UntilAsync(() => r.Service.Status == PushStatus.Off && r.Card.PushLine == "Push off", "off");
        Assert.False(r.Sites.Sites.Single().PushEnabled);
        r.Put("c.pkg", 1000);
        for (var i = 0; i < 20; i++) { r.Time.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(10, Ct); }
        Assert.Null(r.Mark("c.pkg"));
    }

    [Fact]
    public async Task Rescan_now_retries_a_target_folder_problem()
    {
        await using var r = await Rig.StartAsync(before: f => f.DenyFolder("/data"));
        r.Put("a.pkg", 1000);
        await r.UntilAsync(() => r.Card.PushLine?.StartsWith("Target folder problem: ") == true, "target problem");
        for (var i = 0; i < 10; i++) { r.Time.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(10, Ct); }
        Assert.Null(r.Mark("a.pkg")); // no loop

        r.Fake.AllowFolder("/data");
        r.Overview.RescanNowCommand.Execute(r.Card);
        await r.UntilAsync(() => r.Mark("a.pkg") == PushMark.Sent, "sent after rescan");
        await r.UntilAsync(() => r.Card.PushLine == "All sent", "all sent");
    }

    [Fact]
    public async Task Open_staging_folder_opens_the_folder_only()
    {
        await using var r = await Rig.StartAsync(pushOn: false);
        r.Overview.OpenStagingFolderCommand.Execute(r.Card);
        Assert.Equal([r.Staging], r.Launcher.Launched);

        Directory.Delete(r.Staging);
        File.WriteAllText(r.Staging, "not a folder");
        r.Overview.OpenStagingFolderCommand.Execute(r.Card);
        Assert.Single(r.Launcher.Launched); // never starts a file
    }

    [Fact]
    public async Task Held_file_push_anyway()
    {
        await using var r = await Rig.StartAsync();
        var path = r.Put("phone.mp4", 5000);
        r.Hub.OnServerWrite(new FileWriteEvent(path, FileWriteStage.Started));
        r.Hub.OnServerWrite(new FileWriteEvent(path, FileWriteStage.Incomplete));
        await r.UntilAsync(() => r.Card.Held.Count == 1, "held shown");
        var held = r.Card.Held.Single();
        Assert.Equal("phone.mp4", held.Name);
        for (var i = 0; i < 10; i++) { r.Time.Advance(TimeSpan.FromSeconds(10)); await Task.Delay(10, Ct); }
        Assert.Equal(PushMark.Incomplete, r.Mark("phone.mp4")); // held, not sent

        r.Overview.PushAnywayCommand.Execute(held);
        await r.UntilAsync(() => r.Mark("phone.mp4") == PushMark.Sent, "pushed anyway");
        await r.UntilAsync(() => r.Card.Held.Count == 0, "hold cleared");
    }

    [Fact]
    public async Task Queue_shows_push_rows_with_inline_overwrite_skip()
    {
        await using var r = await Rig.StartAsync();
        var target = Path.Combine(r.Fake.Root, "data", "ferry");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "a.pkg"), new byte[10]);
        File.WriteAllBytes(Path.Combine(target, "b.pkg"), new byte[10]);
        var a = File.ReadAllBytes(r.Put("a.pkg", 2000));
        r.Put("b.pkg", 2000);

        TransferRowViewModel? Row(string name) => r.Queue.Rows.FirstOrDefault(x => x.Name == name);
        await r.UntilAsync(() =>
        {
            r.Queue.TickAsync().GetAwaiter().GetResult();
            return Row("a.pkg") is { IsPushDecision: true } && Row("b.pkg") is { IsPushDecision: true };
        }, "both wait for a decision");
        Assert.Equal("Push → PS5", Row("a.pkg")!.Source);
        Assert.True(r.Queue.HasRows);

        r.Queue.OverwriteCommand.Execute(Row("a.pkg"));
        r.Queue.SkipCommand.Execute(Row("b.pkg"));
        await r.UntilAsync(() => r.Mark("a.pkg") == PushMark.Sent && r.Mark("b.pkg") == PushMark.Skipped, "decided");
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(target, "a.pkg")));
        Assert.Equal(10, new FileInfo(Path.Combine(target, "b.pkg")).Length); // Skip never touches it
        await r.Queue.TickAsync();
        Assert.False(Row("a.pkg")!.IsPushDecision);
        Assert.Empty(r.Dialogs.Conflicts); // inline, never the pop-up
    }

    [Fact]
    public async Task Waiting_push_rows_show_their_size_and_why()
    {
        await using var r = await Rig.StartAsync(before: f => f.Offline = true);
        r.Put("a.pkg", 2_000_000);
        TransferRowViewModel? Row() => r.Queue.Rows.FirstOrDefault(x => x.Name == "a.pkg");
        await r.UntilAsync(() =>
        {
            r.Queue.TickAsync().GetAwaiter().GetResult();
            return Row() is { State: Ferry.Core.Transfer.TransferState.Paused };
        }, "waiting offline");
        Assert.EndsWith("/ " + Format.Bytes(2_000_000), Row()!.ProgressText); // not "0 B / 0 B"
        Assert.Equal("Waiting for the PS5", Row()!.StateText);
    }

    [Fact]
    public async Task Server_user_row_shows_the_ps5_hint()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Combine("appdata"));
        var sites = new SiteStore(paths.Sites, new InMemorySecretStore());
        var ps5 = sites.Save("PS5 Ruang Tamu", new ConnectionProfile("192.168.1.5", 2121, Protocol.Ftp, "anonymous"), kind: SiteKind.PS5);
        sites.UpdatePush(ps5.Id, dir.Combine("share", "PS5 Ruang Tamu"), "/data/ferry", enabled: true, verifyReadBack: false);
        var users = new UserStore(paths.Users);
        users.AddOrUpdate("phone", "pw-123456", dir.Combine("share"), readOnly: false);          // contains the staging folder
        users.AddOrUpdate("ps5drop", "pw-123456", dir.Combine("share", "PS5 Ruang Tamu"), false); // is the staging folder
        users.AddOrUpdate("other", "pw-123456", dir.Combine("elsewhere"), false);
        users.AddOrUpdate("sibling", "pw-123456", dir.Combine("share", "PS5 Ruang"), false);      // a prefix, not a parent
        var server = new ServerViewModel(paths, () => new AppSettings(), _ => { }, users, new ImmediateDispatcher(), new FakeDialogs(),
            sites: () => sites.Sites);
        string? Hint(string name) => server.Users.Single(u => u.Name == name).PushHint;
        Assert.Equal("→ PS5 Ruang Tamu", Hint("phone"));
        Assert.Equal("→ PS5 Ruang Tamu", Hint("ps5drop"));
        Assert.Null(Hint("other"));
        Assert.Null(Hint("sibling"));
        await server.DisposeAsync();
    }
}
