using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Push;

public class PushServiceTests
{
    /// <summary>A PS5 fake, a staging folder, a fake clock and a push service wired like the app wires it.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public Ps5Fake Fake = null!;
        public readonly TempDir Dir = new();
        public readonly FakeTimeProvider Time = new();
        public readonly SiteLease Lease = new();
        public readonly ConcurrentQueue<string> Log = new();
        public Site Site = null!;
        public ConnectionProfile Profile = null!;
        public PushRecord Record = null!;
        public PushService Service = null!;
        public int Preflights;
        /// <summary>The preflight's own clock. Never advanced by default, so a slow loopback greeting can't be
        /// mistaken for "not answering" while the test advances <see cref="Time"/>; the not-answering test passes
        /// <see cref="Time"/> instead.</summary>
        public TimeProvider PreflightTime = new FakeTimeProvider();

        public string Staging => Dir.Combine("staging");
        public string RecordPath => Dir.Combine("push", "site.json");
        public StagingScanner Scanner = null!;

        public static async Task<Rig> StartAsync(Func<Rig, Site, Site>? edit = null, Func<ConnectionProfile, ConnectionProfile>? profile = null,
            bool start = true, Action<Rig>? before = null)
        {
            var r = new Rig { Fake = await Ps5Fake.StartAsync() };
            Directory.CreateDirectory(r.Staging);
            r.Profile = profile?.Invoke(r.Fake.Profile) ?? r.Fake.Profile;
            var site = new Site(Guid.NewGuid(), "PS5 Ruang Tamu", r.Profile with { Password = null }, null, null, null)
            {
                Kind = SiteKind.PS5,
                StagingFolder = r.Staging,
                PushEnabled = true,
            };
            r.Site = edit?.Invoke(r, site) ?? site;
            before?.Invoke(r);
            if (start) r.NewService();
            return r;
        }

        public PushService NewService()
        {
            Record = PushRecord.Load(RecordPath);
            var scanner = Scanner = new StagingScanner(Staging, Record, Time);
            Service = new PushService(Site, Profile, Lease, Record, scanner, Time,
                p => RemoteFactory.Create(p, Ps5Fake.NoTrust),
                (host, port, ct) => { Interlocked.Increment(ref Preflights); return Ps5Preflight.CheckAsync(host, port, PreflightTime, ct); });
            Service.Log += Log.Enqueue;
            Service.Start();
            return Service;
        }

        public string Put(string rel, int size, out byte[] data)
        {
            data = RandomNumberGenerator.GetBytes(size);
            var p = Path.Combine(Staging, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data);
            return p;
        }

        public string OnPs5(string rel) => Path.Combine(Fake.Root, "data", "ferry", rel.Replace('/', Path.DirectorySeparatorChar));

        public PushMark? Mark(string rel) => Record.Get(rel)?.Mark;

        public PushMark? MarkNow(string path, string rel)
        {
            var fi = new FileInfo(path);
            return Record.GetVersion(rel, fi.Length, fi.LastWriteTimeUtc)?.Mark;
        }

        public TransferItem? Item(string name) => Service.Queue.Snapshot().LastOrDefault(i => i.Name == name);

        /// <summary>Advances the fake clock in steps until the condition holds (real-time cap 60 s).</summary>
        public async Task UntilAsync(Func<bool> done, double step = 1, string? what = null)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException(what ?? "condition never held");
                Time.Advance(TimeSpan.FromSeconds(step));
                await Task.Delay(20);
            }
        }

        /// <summary>Real-time wait without moving the fake clock.</summary>
        public static async Task EventuallyAsync(Func<bool> done, string? what = null)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException(what ?? "condition never held");
                await Task.Delay(10);
            }
        }

        public async Task AdvanceAsync(double seconds)
        {
            Time.Advance(TimeSpan.FromSeconds(seconds));
            await Task.Delay(150); // let the loop and queue react
        }

        /// <summary>Waits for re-check number <paramref name="n"/> and for its result to be handled (the service then
        /// arms its next re-check from the clock as it is now).</summary>
        public async Task RecheckedAsync(int n, string what)
        {
            await EventuallyAsync(() => Preflights == n, what);
            await EventuallyAsync(() => Service.Queue.Snapshot().All(i => i.State != TransferState.Queued && i.State != TransferState.Running), what);
            await Task.Delay(150);
        }

        public int Count(string verb) => Fake.Commands.Count(c => c.StartsWith(verb + " ", StringComparison.Ordinal));

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            await Fake.DisposeAsync();
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task Pushes_a_staged_file_and_marks_it_sent()
    {
        await using var r = await Rig.StartAsync();
        var p = r.Put("a.pkg", 300_000, out var data);
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        await Rig.EventuallyAsync(() => r.Service.Status == PushStatus.AllSent);
        Assert.Equal("All sent", r.Service.StatusText);
        Assert.True(File.Exists(p)); // staged files are never deleted
        Assert.Null(r.Lease.Holder);
    }

    [Fact]
    public async Task Max_one_connection_while_pushing_with_a_retry()
    {
        await using var r = await Rig.StartAsync();
        r.Fake.DropAfter(100_000);
        var p = r.Put("big.pkg", 1_000_000, out var data);
        await r.UntilAsync(() => r.MarkNow(p, "big.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("big.pkg")));
        Assert.Equal(2, r.Item("big.pkg")!.Attempts);
        Assert.Equal(1, r.Fake.MaxConcurrent);
        Assert.Equal(1, r.Fake.MaxConcurrentData);
    }

    [Fact]
    public async Task Offline_then_back_online_starts_the_push()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("a.pkg", 50_000, out var data);
        await r.UntilAsync(() => r.Service.Status == PushStatus.Offline);
        Assert.Equal("PS5 offline — 1 waiting", r.Service.StatusText);
        var first = r.Preflights;
        await r.RecheckedAsync(first, "first check");
        Assert.Equal(0, r.Item("a.pkg")!.Attempts);

        // 10 s, then 30 s, then every 60 s
        await r.AdvanceAsync(9.5);
        Assert.Equal(first, r.Preflights);
        await r.AdvanceAsync(0.5);
        await r.RecheckedAsync(first + 1, "re-check after 10 s");
        await r.AdvanceAsync(29.5);
        Assert.Equal(first + 1, r.Preflights);
        await r.AdvanceAsync(0.5);
        await r.RecheckedAsync(first + 2, "re-check after 30 s");
        await r.AdvanceAsync(59.5);
        Assert.Equal(first + 2, r.Preflights);
        await r.AdvanceAsync(0.5);
        await r.RecheckedAsync(first + 3, "re-check after 60 s");
        await r.AdvanceAsync(60);
        await r.RecheckedAsync(first + 4, "and every 60 s after");
        Assert.Equal(0, r.Item("a.pkg")!.Attempts);

        r.Fake.Offline = false;
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent, step: 5);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Single(r.Log, l => l.Contains("PS5 offline"));
        Assert.Single(r.Log, l => l.Contains("pushing"));
    }

    [Fact]
    public async Task Cancel_of_a_waiting_file_is_remembered_across_rescan_and_restart()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("a.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.StatusText == "PS5 offline — 1 waiting", what: "waiting offline");
        var id = r.Item("a.pkg")!.Id;
        r.Service.Cancel(id);
        Assert.Equal(PushMark.Cancelled, r.MarkNow(p, "a.pkg"));
        r.Service.RescanNow();
        r.Fake.Offline = false;
        for (var i = 0; i < 12; i++) await r.AdvanceAsync(10);
        Assert.Single(r.Service.Queue.Snapshot(), i => i.Name == "a.pkg"); // no new row
        Assert.False(File.Exists(r.OnPs5("a.pkg")));
        Assert.Equal("All sent", r.Service.StatusText);

        await r.Service.DisposeAsync();
        r.NewService();
        for (var i = 0; i < 12; i++) await r.AdvanceAsync(10);
        Assert.Empty(r.Service.Queue.Snapshot());
    }

    [Fact]
    public async Task The_recheck_item_ending_any_way_does_not_stall_push()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        r.Put("a.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.StatusText == "PS5 offline — 1 waiting", what: "a waiting");
        var pb = r.Put("b.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.StatusText == "PS5 offline — 2 waiting", what: "b waiting");
        r.Service.Queue.Cancel(r.Item("a.pkg")!.Id); // the oldest — the one the next re-check would use — ends
        r.Fake.Offline = false;
        await r.UntilAsync(() => r.MarkNow(pb, "b.pkg") == PushMark.Sent, step: 5, what: "b pushed after the PS5 came back");
    }

    [Fact]
    public async Task A_failed_push_is_shown_and_retried_after_restart()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("a.pkg", 1000, out var data);
        await r.UntilAsync(() => r.Service.StatusText == "PS5 offline — 1 waiting", what: "waiting offline");
        using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None)) // every attempt fails to read it
        {
            r.Fake.Offline = false;
            await r.UntilAsync(() => r.Item("a.pkg")?.State == TransferState.Failed, what: "failed after 5 attempts");
            await r.UntilAsync(() => r.Service.StatusText == "1 failed", what: "card says so");
            // The record is written when the item settles, a moment after its state shows Failed.
            await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Failed, what: "recorded as failed");
        }
        await r.Service.DisposeAsync();
        r.NewService(); // a restart tries a failed version once more
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent, what: "sent after restart");
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        await r.UntilAsync(() => r.Service.StatusText == "All sent", what: "all sent");
    }

    [Theory]
    [InlineData(PushMark.InProgress, 0)]    // half-pushed to the old place: would be resumed (APPE) onto the new place's file
    [InlineData(PushMark.Sent, 5)]          // an earlier version sent to the old place: would overwrite the new place's file
    public async Task A_record_from_another_target_never_touches_a_file_ferry_did_not_write(PushMark mark, int sizeDelta)
    {
        await using var r = await Rig.StartAsync(edit: (_, s) => s with { PushTarget = "/data/pkg" }, start: false);
        var p = r.Put("game.pkg", 200_000, out _);
        var fi = new FileInfo(p);
        var record = PushRecord.Load(r.RecordPath);
        record.Set(new PushEntry("game.pkg", fi.Length + sizeDelta, sizeDelta == 0 ? fi.LastWriteTimeUtc : fi.LastWriteTimeUtc.AddHours(-1),
            mark, DateTimeOffset.UnixEpoch, null, $"127.0.0.1:{r.Fake.Port}/data/ferry"));
        record.Save();
        var foreign = Path.Combine(r.Fake.Root, "data", "pkg", "game.pkg");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        var theirs = RandomNumberGenerator.GetBytes(mark == PushMark.InProgress ? 50_000 : 300_000);
        File.WriteAllBytes(foreign, theirs);

        r.NewService();
        await r.UntilAsync(() => r.Item("game.pkg")?.State == TransferState.NeedsDecision, what: "asks instead");
        Assert.Equal(theirs, File.ReadAllBytes(foreign)); // untouched
        Assert.Equal(0, r.Count("APPE"));
    }

    [Fact]
    public async Task Reading_held_files_never_walks_the_staging_folder()
    {
        // The card reads Held on the UI thread at every progress change: it must be a cached answer.
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("phone.mp4", 1000, out _);
        r.Service.OnServerWrite(new Ferry.Core.Server.FileWriteEvent(p, Ferry.Core.Server.FileWriteStage.Incomplete));
        await r.UntilAsync(() => r.Service.Held.Count == 1, what: "held");
        var walks = r.Scanner.Walks;
        for (var i = 0; i < 100; i++) Assert.Equal("phone.mp4", Assert.Single(r.Service.Held).RelativePath);
        // The service's own loop may walk now and then meanwhile; a read that walked would add a hundred.
        Assert.InRange(r.Scanner.Walks - walks, 0, 20);
    }

    [Fact]
    public async Task Not_answering_goes_on_the_offline_schedule()
    {
        await using var r = await Rig.StartAsync(before: x => { x.Fake.Silent = true; x.PreflightTime = x.Time; });
        var p = r.Put("a.pkg", 10_000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.NotAnswering, step: 0.5);
        Assert.Equal("PS5 not answering (busy?) — 1 waiting", r.Service.StatusText);
        Assert.Equal(0, r.Item("a.pkg")!.Attempts);
        r.Fake.Silent = false;
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent, step: 0.5);
        Assert.Single(r.Log, l => l.Contains("not answering"));
    }

    [Fact]
    public async Task A_ps5_that_greets_late_gets_the_push_by_itself()
    {
        // Live: PS5 + ftpsrv starting up — connections accepted, no greeting for a while, then normal. With ftpsrv's one
        // slot, any connection Ferry left open meanwhile would be served first and keep the PS5 busy for good.
        await using var r = await Rig.StartAsync(before: x => { x.Fake.OneSlot = true; x.Fake.Silent = true; x.PreflightTime = x.Time; });
        var p = r.Put("a.pkg", 50_000, out var data);
        await r.UntilAsync(() => r.Service.Status == PushStatus.NotAnswering, step: 0.5, what: "not answering");
        var first = r.Preflights;
        await r.UntilAsync(() => r.Preflights >= first + 3, step: 0.5, what: "three more checks while it stays quiet");
        await r.UntilAsync(() => r.Service.Status == PushStatus.NotAnswering && r.Lease.Holder == null, step: 0.5, what: "last check over");
        r.Fake.Silent = false; // ftpsrv answers now; nobody touches Ferry
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent, step: 0.5, what: "pushed by itself");
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(1, r.Count("USER"));
    }

    [Fact]
    public async Task Not_answering_says_when_this_pc_holds_another_connection_to_the_ps5()
    {
        await using var r = await Rig.StartAsync(before: x => { x.Fake.OneSlot = true; x.PreflightTime = x.Time; });
        using var other = new TcpClient(); // another program (or a stuck connection) on this PC has ftpsrv's slot
        await other.ConnectAsync(System.Net.IPAddress.Loopback, r.Fake.Port);
        await Rig.EventuallyAsync(() => r.Fake.Accepted == 1, "other connected");
        r.Put("a.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.NotAnswering, step: 0.5, what: "not answering");
        Assert.Contains(r.Log, l => l.Contains("not answering") && l.Contains("1 other connection from this PC"));
    }

    [Fact]
    public async Task Login_refused_stops_push_without_an_offline_loop()
    {
        await using var r = await Rig.StartAsync(profile: p => p with { Password = "salah" });
        r.Put("a.pkg", 1000, out _);
        r.Put("b.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.LoginRefused);
        Assert.Equal("Login refused — check the site", r.Service.StatusText);
        var accepted = r.Fake.Accepted;
        for (var i = 0; i < 30; i++) await r.AdvanceAsync(10);
        Assert.Equal(accepted, r.Fake.Accepted);
        Assert.Equal(PushStatus.LoginRefused, r.Service.Status);
        Assert.Single(r.Log, l => l.Contains("Login refused"));
        Assert.Null(r.Mark("a.pkg")); // not the file's fault: no Failed mark
        Assert.Null(r.Lease.Holder);
    }

    [Fact]
    public async Task Missing_target_folder_is_created()
    {
        await using var r = await Rig.StartAsync();
        var p = r.Put("games/sub/x.pkg", 2000, out var data);
        await r.UntilAsync(() => r.MarkNow(p, "games/sub/x.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("games/sub/x.pkg")));
        Assert.Contains(r.Fake.Commands, c => c.StartsWith("MKD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Denied_target_folder_pauses_with_target_problem()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.DenyFolder("/data"));
        r.Put("a.pkg", 1000, out _);
        r.Put("b.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.TargetProblem);
        Assert.StartsWith("Target folder problem: ", r.Service.StatusText);
        Assert.Contains("Permission denied", r.Service.StatusText);
        var accepted = r.Fake.Accepted;
        for (var i = 0; i < 30; i++) await r.AdvanceAsync(10);
        Assert.Equal(accepted, r.Fake.Accepted);
        Assert.Null(r.Mark("a.pkg"));
    }

    [Fact]
    public async Task Resume_only_for_ferrys_own_interrupted_version()
    {
        await using var r = await Rig.StartAsync(start: false);
        var p = r.Put("a.pkg", 500_000, out var data);
        Directory.CreateDirectory(Path.GetDirectoryName(r.OnPs5("a.pkg"))!);
        File.WriteAllBytes(r.OnPs5("a.pkg"), data[..200_000]);
        var fi = new FileInfo(p);
        var rec = PushRecord.Load(r.RecordPath);
        rec.Set(new PushEntry("a.pkg", fi.Length, fi.LastWriteTimeUtc, PushMark.InProgress, DateTimeOffset.UnixEpoch, null));
        rec.Save();
        r.NewService();
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(1, r.Count("APPE"));
        Assert.Equal(0, r.Count("STOR"));
    }

    [Fact]
    public async Task Ferrys_earlier_version_is_overwritten_from_zero()
    {
        await using var r = await Rig.StartAsync(start: false);
        var p = r.Put("a.pkg", 200_000, out var data);
        Directory.CreateDirectory(Path.GetDirectoryName(r.OnPs5("a.pkg"))!);
        File.WriteAllBytes(r.OnPs5("a.pkg"), new byte[50_000]);
        var rec = PushRecord.Load(r.RecordPath);
        rec.Set(new PushEntry("a.pkg", 50_000, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), PushMark.Sent, DateTimeOffset.UnixEpoch, null));
        rec.Save();
        r.NewService();
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(0, r.Count("APPE"));
        Assert.Equal(1, r.Count("STOR"));
    }

    [Fact]
    public async Task Unknown_smaller_file_asks_and_is_never_appended()
    {
        await using var r = await Rig.StartAsync(start: false);
        var p = r.Put("a.pkg", 5000, out var data);
        var theirs = RandomNumberGenerator.GetBytes(1000);
        Directory.CreateDirectory(Path.GetDirectoryName(r.OnPs5("a.pkg"))!);
        File.WriteAllBytes(r.OnPs5("a.pkg"), theirs);
        r.NewService();
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Asked);
        var item = r.Item("a.pkg")!;
        Assert.Equal(TransferState.NeedsDecision, item.State);
        Assert.Equal(theirs, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(0, r.Count("APPE") + r.Count("STOR"));
        Assert.Null(r.Lease.Holder); // asking doesn't hold the PS5

        r.Service.Resolve(item.Id, ConflictAction.Overwrite);
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(0, r.Count("APPE"));
    }

    [Fact]
    public async Task Same_size_unknown_file_is_marked_sent_without_transfer()
    {
        await using var r = await Rig.StartAsync(start: false);
        var p = r.Put("a.pkg", 5000, out _);
        Directory.CreateDirectory(Path.GetDirectoryName(r.OnPs5("a.pkg"))!);
        File.WriteAllBytes(r.OnPs5("a.pkg"), new byte[5000]);
        r.NewService();
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal("already there", r.Record.Get("a.pkg")!.Note);
        Assert.Equal(0, r.Count("APPE") + r.Count("STOR"));
        Assert.Equal(new byte[5000], File.ReadAllBytes(r.OnPs5("a.pkg")));
    }

    [Fact]
    public async Task Skip_is_remembered_across_rescan_and_restart()
    {
        await using var r = await Rig.StartAsync(start: false);
        var p = r.Put("a.pkg", 5000, out _);
        Directory.CreateDirectory(Path.GetDirectoryName(r.OnPs5("a.pkg"))!);
        File.WriteAllBytes(r.OnPs5("a.pkg"), new byte[10]);
        r.NewService();
        await r.UntilAsync(() => r.Item("a.pkg")?.State == TransferState.NeedsDecision);
        r.Service.Resolve(r.Item("a.pkg")!.Id, ConflictAction.Skip);
        await Rig.EventuallyAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Skipped);

        r.Service.RescanNow();
        for (var i = 0; i < 10; i++) await r.AdvanceAsync(10);
        Assert.Single(r.Service.Queue.Snapshot());

        await r.Service.DisposeAsync();
        r.NewService();
        for (var i = 0; i < 10; i++) await r.AdvanceAsync(10);
        Assert.Empty(r.Service.Queue.Snapshot());
        Assert.Equal(0, r.Count("APPE") + r.Count("STOR"));
        Assert.Equal(new byte[10], File.ReadAllBytes(r.OnPs5("a.pkg")));
    }

    [Fact]
    public async Task Consecutive_files_share_one_connection_when_nobody_waits()
    {
        await using var r = await Rig.StartAsync();
        var files = new List<(string Name, string Path, byte[] Data)>();
        foreach (var n in new[] { "a.pkg", "b.pkg", "c.pkg" }) files.Add((n, r.Put(n, 100_000, out var d), d));
        await r.UntilAsync(() => files.All(f => r.MarkNow(f.Path, f.Name) == PushMark.Sent), what: "all sent");
        foreach (var f in files) Assert.Equal(f.Data, File.ReadAllBytes(r.OnPs5(f.Name)));
        Assert.Equal(1, r.Count("USER")); // one login for the three files
        Assert.Equal(1, r.Preflights);
        Assert.Equal(1, r.Fake.MaxConcurrent);
        await Rig.EventuallyAsync(() => r.Lease.Holder == null && r.Fake.Current == 0, "lets go when nothing is left");
    }

    [Fact]
    public async Task Someone_waiting_gets_the_ps5_between_files()
    {
        await using var r = await Rig.StartAsync();
        r.Fake.PauseAfter(50_000);
        var files = new List<(string Name, string Path)>();
        foreach (var n in new[] { "a.pkg", "b.pkg", "c.pkg" }) files.Add((n, r.Put(n, 200_000, out _)));
        await r.UntilAsync(() => r.Fake.DataPaused, what: "first file mid-way");
        var browse = r.Lease.AcquireAsync("listing", CancellationToken.None);
        Assert.False(browse.IsCompleted);

        r.Fake.ReleaseData();
        await using (await browse.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None))
        {
            // The push finished the file it was on, closed its connection and let go: the PS5 is Browse's alone.
            Assert.Equal(1, files.Count(f => r.MarkNow(f.Path, f.Name) == PushMark.Sent));
            Assert.DoesNotContain(r.Service.Queue.Snapshot(), i => i.State == TransferState.Running);
            await Rig.EventuallyAsync(() => r.Fake.Current == 0, "push connection closed");
        }
        await r.UntilAsync(() => files.All(f => r.MarkNow(f.Path, f.Name) == PushMark.Sent), what: "the rest sent after");
        Assert.Equal(2, r.Count("USER")); // the two files after Browse share one connection again
        Assert.Equal(1, r.Fake.MaxConcurrent);
    }

    [Fact]
    public async Task Push_off_mid_file_pauses_and_releases_the_lease()
    {
        await using var r = await Rig.StartAsync();
        r.Fake.PauseAfter(200_000);
        var p = r.Put("a.pkg", 1_000_000, out var data);
        await r.UntilAsync(() => r.Fake.DataPaused, what: "mid-file");
        Assert.NotNull(r.Lease.Holder);
        Assert.Equal(PushMark.InProgress, r.MarkNow(p, "a.pkg"));

        await r.Service.SetEnabledAsync(false);
        Assert.Null(r.Lease.Holder);
        Assert.Equal(TransferState.Paused, r.Item("a.pkg")!.State);
        Assert.Equal(PushStatus.Off, r.Service.Status);
        Assert.Equal("Push off", r.Service.StatusText);
        r.Fake.ReleaseData();
        await Rig.EventuallyAsync(() => r.Fake.CurrentData == 0 && r.Fake.Current == 0);

        await r.Service.SetEnabledAsync(true);
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(1, r.Count("APPE"));
        Assert.Equal(1, r.Fake.MaxConcurrent);
    }

    [Fact]
    public async Task Restart_mid_file_resumes_with_appe()
    {
        await using var r = await Rig.StartAsync();
        r.Fake.PauseAfter(200_000);
        var p = r.Put("a.pkg", 1_000_000, out var data);
        await r.UntilAsync(() => r.Fake.DataPaused, what: "mid-file");

        await r.Service.DisposeAsync(); // Ferry closes in the middle of the file
        Assert.Null(r.Lease.Holder);
        Assert.Equal(PushMark.InProgress, PushRecord.Load(r.RecordPath).Get("a.pkg")!.Mark);
        r.Fake.ReleaseData();
        await Rig.EventuallyAsync(() => r.Fake.CurrentData == 0 && r.Fake.Current == 0);

        r.NewService(); // and starts again
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5("a.pkg")));
        Assert.Equal(1, r.Count("APPE"));
        Assert.Equal(1, r.Count("STOR"));
    }

    [Fact]
    public async Task File_changed_during_push_is_pushed_again()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("a.pkg", 100_000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.Offline);
        var v2 = RandomNumberGenerator.GetBytes(150_000); // the phone sends a new copy while the item waits
        File.WriteAllBytes(p, v2);
        r.Fake.Offline = false;
        await r.UntilAsync(() => r.MarkNow(p, "a.pkg") == PushMark.Sent, step: 5);
        Assert.Equal(v2, File.ReadAllBytes(r.OnPs5("a.pkg")));
    }

    [Fact]
    public async Task Deleted_staged_file_is_dropped_quietly()
    {
        await using var r = await Rig.StartAsync(before: x => x.Fake.Offline = true);
        var p = r.Put("a.pkg", 1000, out _);
        await r.UntilAsync(() => r.Service.Status == PushStatus.Offline);
        File.Delete(p);
        r.Fake.Offline = false;
        await r.UntilAsync(() => r.Service.Status == PushStatus.AllSent, step: 5);
        await Rig.EventuallyAsync(() => r.Service.Queue.Snapshot().Count == 0);
        Assert.Null(r.Mark("a.pkg"));
        Assert.Equal(0, r.Service.Waiting);
    }

    [Fact]
    public async Task Unicode_and_long_names_keep_their_name()
    {
        await using var r = await Rig.StartAsync();
        var name = "Permainan Ruang Tamu ゲーム " + new string('x', 110) + ".pkg";
        var rel = "Lagu Raya/日本/" + name;
        var p = r.Put(rel, 3000, out var data);
        await r.UntilAsync(() => r.MarkNow(p, rel) == PushMark.Sent);
        Assert.Equal(data, File.ReadAllBytes(r.OnPs5(rel)));
    }

    [Fact]
    public async Task Half_uploaded_file_via_ferry_server_is_not_pushed()
    {
        await using var r = await Rig.StartAsync();
        var server = await TestServer.StartAsync();
        server.Users.AddOrUpdate("phone", "fon12345", r.Staging, false);
        server.Server.FileWrite += r.Service.OnServerWrite;
        var started = 0;
        server.Server.FileWrite += e => { if (e.Stage == Ferry.Core.Server.FileWriteStage.Started) Interlocked.Increment(ref started); };
        var (raw, _) = await RawFtp.ConnectAsync(server.Port);
        using (raw)
        {
            await raw.LoginAsync("phone", "fon12345");
            Assert.StartsWith("200", await raw.SendAsync("TYPE I"));
            var dataEp = await raw.PasvAsync();
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(dataEp);
            Assert.StartsWith("150", await raw.SendAsync("STOR video.mp4"));
            await tcp.GetStream().WriteAsync(new byte[100_000]);
            await Rig.EventuallyAsync(() => Volatile.Read(ref started) == 1);
            await Task.Delay(100); // some of the bytes reach the file
            await server.DisposeAsync(); // the upload is cut off
        }
        for (var i = 0; i < 30; i++) await r.AdvanceAsync(10);
        Assert.False(File.Exists(r.OnPs5("video.mp4")));
        Assert.Equal(["video.mp4"], r.Service.Held.Select(h => h.RelativePath));

        r.Service.PushAnyway("video.mp4");
        await r.UntilAsync(() => File.Exists(r.OnPs5("video.mp4")) && r.Mark("video.mp4") == PushMark.Sent);
    }

    [Fact]
    public async Task Push_off_at_start_pushes_nothing()
    {
        await using var r = await Rig.StartAsync(edit: (_, s) => s with { PushEnabled = false });
        r.Put("a.pkg", 1000, out _);
        for (var i = 0; i < 10; i++) await r.AdvanceAsync(10);
        Assert.Equal(PushStatus.Off, r.Service.Status);
        Assert.Equal(0, r.Fake.Accepted);
        Assert.Empty(r.Service.Queue.Snapshot());
    }

    [Fact]
    public void Old_sites_load_with_push_defaults()
    {
        var site = System.Text.Json.JsonSerializer.Deserialize<Site>(
            """{"Id":"8a0b3b52-1111-4a5e-9a1e-0c1d2e3f4a5b","Name":"PS5","ProfileWithoutSecret":{"Host":"192.168.1.5","Port":2121,"Protocol":0,"User":"a","Password":null,"PrivateKeyPath":null,"PinnedFingerprint":null},"Folder":null,"LastRemotePath":null,"LastLocalPath":null,"Kind":1}""")!;
        Assert.Equal("/data/ferry", site.PushTarget);
        Assert.False(site.PushEnabled);
        Assert.False(site.PushVerifyReadBack);
        Assert.Null(site.StagingFolder);
    }
}
