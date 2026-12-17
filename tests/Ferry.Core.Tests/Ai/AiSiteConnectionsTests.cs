using System.Diagnostics;
using Ferry.Core.Ai;
using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests.Ai;

public class AiSiteConnectionsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static async Task WaitUntilAsync(Func<bool> cond, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(5); }
    }

    private static Site SiteFor(ConnectionProfile p, SiteKind kind = SiteKind.PC) =>
        new(Guid.NewGuid(), kind == SiteKind.PS5 ? "PS5" : "PC", p, null, null, null) { Kind = kind, AiEnabled = true, AiRemoteFolder = "/" };

    private static AiSiteConnections Make(Site site, Func<ConnectionProfile, IRemoteFileSystem> factory, TimeProvider time,
        SiteLeaseRegistry? leases = null, IFileSystem? local = null) =>
        new(id => id == site.Id ? site : null, s => s.ProfileWithoutSecret, factory, leases ?? new SiteLeaseRegistry(),
            new DestinationLocks(), local ?? new JailedFileSystem(() => []), time);

    [Fact]
    public async Task Listing_twice_reuses_one_connection_then_closes_after_idle()
    {
        await using var s = await TestServer.StartAsync();
        var site = SiteFor(new ConnectionProfile("127.0.0.1", s.Port, Protocol.Ftp, TestServer.User, TestServer.Pass));
        var time = new FakeTimeProvider();
        var made = 0;
        await using var c = Make(site, p => { Interlocked.Increment(ref made); return RemoteFactory.Create(p, new FakeTrust(true)); }, time);
        await c.UseAsync(site, r => r.ListAsync("/", Ct), Ct);
        await c.UseAsync(site, r => r.ListAsync("/", Ct), Ct);
        Assert.Equal(1, made);
        Assert.Single(s.Server.Sessions);
        time.Advance(AiSiteConnections.Idle - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Single(s.Server.Sessions);
        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => s.Server.Sessions.Count == 0);
    }

    [Fact]
    public async Task Ps5_listing_takes_the_lease_and_waits_for_a_push()
    {
        await using var fake = await Ps5Fake.StartAsync();
        var site = SiteFor(fake.Profile, SiteKind.PS5);
        var leases = new SiteLeaseRegistry();
        await using var c = Make(site, p => RemoteFactory.Create(p, Ps5Fake.NoTrust), new FakeTimeProvider(), leases);
        var push = await leases.Get(site.Id).AcquireAsync("pushing a.pkg", Ct);
        var use = c.UseAsync(site, r => r.ListAsync("/", Ct), Ct, who: "claude.exe");
        await Task.Delay(100);
        Assert.False(use.IsCompleted);
        Assert.Equal(0, fake.Accepted);
        await push.DisposeAsync();
        await use.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("AI helper: claude.exe", leases.Get(site.Id).Holder?.What); // still held, connection kept open
        // The next push doesn't wait for the 60 s idle: the AI lets go as soon as someone waits.
        await using var next = await leases.Get(site.Id).AcquireAsync("pushing b.pkg", Ct).WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => fake.Current == 0);
        Assert.Equal(1, fake.MaxConcurrent);
    }

    [Fact]
    public async Task Two_ai_calls_on_one_ps5_never_open_two_connections()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.OneSlot = true;
        using var dir = new TempDir();
        File.WriteAllBytes(dir.Combine("up.bin"), new byte[50_000]);
        var site = SiteFor(fake.Profile, SiteKind.PS5);
        var local = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);
        await using var c = Make(site, p => RemoteFactory.Create(p, Ps5Fake.NoTrust), new FakeTimeProvider(), local: local);
        var item = c.QueueFor(site).EnqueueUpload(dir.Combine("up.bin"), "/up.bin");
        var a = c.UseAsync(site, r => r.ListAsync("/", Ct), Ct);
        var b = c.UseAsync(site, r => r.ListAsync("/", Ct), Ct);
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(20));
        await c.QueueFor(site).WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Completed, item.State);
        Assert.Equal(1, fake.MaxConcurrent);
    }

    [Fact]
    public async Task DropSite_cancels_queued_ai_items_and_closes()
    {
        using var dir = new TempDir();
        var server = new MemoryServer { Gate = new SemaphoreSlim(0) };
        server.Files["/a.bin"] = new byte[200_000];
        server.Files["/b.bin"] = new byte[10];
        var site = SiteFor(new ConnectionProfile("mem", 21, Protocol.Ftp, "u", "p"));
        var opened = new List<IRemoteFileSystem>();
        var local = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);
        await using var c = Make(site, _ => { var r = server.Connect(); lock (opened) opened.Add(r); return r; }, new FakeTimeProvider(), local: local);
        await c.UseAsync(site, r => r.ListAsync("/", Ct), Ct);
        var q = c.QueueFor(site);
        var first = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        var second = q.EnqueueDownload("/b.bin", dir.Combine("b.bin"));
        await WaitUntilAsync(() => first.State == TransferState.Running && first.TransferredBytes >= 0 && server.ReadOffsets.Count > 0);
        var changed = 0;
        c.QueuesChanged += () => changed++;
        await c.DropSiteAsync(site.Id);
        Assert.Equal(TransferState.Cancelled, first.State);
        Assert.Equal(TransferState.Cancelled, second.State);
        Assert.Empty(c.Queues);
        Assert.True(changed > 0);
        lock (opened) Assert.All(opened, r => Assert.False(r.IsConnected));
        Assert.False(File.Exists(dir.Combine("a.bin")));
    }

    [Fact]
    public async Task An_idle_queue_is_removed()
    {
        using var dir = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = [1, 2, 3];
        var site = SiteFor(new ConnectionProfile("mem", 21, Protocol.Ftp, "u", "p"));
        var time = new FakeTimeProvider();
        var local = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);
        await using var c = Make(site, _ => server.Connect(), time, local: local);
        var q = c.QueueFor(site);
        var item = q.EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        await q.WhenIdleAsync(Ct);
        Assert.True(item.State == TransferState.Completed, item.Error);
        Assert.Single(c.Queues);
        var changed = 0;
        c.QueuesChanged += () => changed++;
        time.Advance(AiSiteConnections.Idle);
        await WaitUntilAsync(() => c.Queues.Count == 0);
        Assert.True(changed > 0);
        Assert.NotSame(q, c.QueueFor(site)); // a later call opens a fresh one
    }

    [Fact]
    public async Task A_queue_with_work_waiting_on_a_decision_is_kept()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("a.bin"), "old");
        var server = new MemoryServer();
        server.Files["/a.bin"] = [1, 2, 3];
        var site = SiteFor(new ConnectionProfile("mem", 21, Protocol.Ftp, "u", "p"));
        var time = new FakeTimeProvider();
        var local = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);
        await using var c = Make(site, _ => server.Connect(), time, local: local);
        var item = c.QueueFor(site).EnqueueDownload("/a.bin", dir.Combine("a.bin"));
        await WaitUntilAsync(() => item.State == TransferState.NeedsDecision);
        time.Advance(AiSiteConnections.Idle * 3);
        await Task.Delay(50);
        Assert.Single(c.Queues);
    }

    [Fact]
    public async Task A_download_outside_the_ai_folders_is_refused_by_the_queue()
    {
        using var dir = new TempDir();
        using var other = new TempDir();
        var server = new MemoryServer();
        server.Files["/a.bin"] = [1, 2, 3];
        var site = SiteFor(new ConnectionProfile("mem", 21, Protocol.Ftp, "u", "p"));
        var local = new JailedFileSystem(() => [new AiFolder("Work", dir.Path, ReadOnly: false)]);
        await using var c = Make(site, _ => server.Connect(), new FakeTimeProvider(), local: local);
        var item = c.QueueFor(site).EnqueueDownload("/a.bin", other.Combine("a.bin"));
        await c.QueueFor(site).WhenIdleAsync(Ct);
        Assert.Equal(TransferState.Failed, item.State);
        Assert.False(File.Exists(other.Combine("a.bin")));
        Assert.False(File.Exists(other.Combine("a.bin" + TransferQueue.PartSuffix)));
    }
}
