using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;

namespace Ferry.Core.Ai;

/// <summary>
/// The AI helpers' own connections and queues, one of each per AI site. A short-lived connection serves list/mkdir/
/// rename/delete and closes after <see cref="Idle"/>; a queue (parallelism 1) carries transfers and is removed after
/// <see cref="Idle"/> with nothing left to do. A PS5 goes through its <see cref="SiteLease"/> both ways, so the one
/// connection rule holds with Browse and Push; an AI holding the lease idle lets go as soon as anyone waits for it.
/// </summary>
public sealed class AiSiteConnections(
    Func<Guid, Site?> site,
    Func<Site, ConnectionProfile> profile,
    Func<ConnectionProfile, IRemoteFileSystem> factory,
    SiteLeaseRegistry leases,
    DestinationLocks locks,
    IFileSystem aiLocal,
    TimeProvider time) : IAsyncDisposable
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(60);

    private sealed class Entry(Site site)
    {
        public Site Site = site;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly CancellationTokenSource Life = new();
        public IRemoteFileSystem? Connection;
        public LeaseHandle? Held;
        public ITimer? ConnectionTimer;
        public TransferQueue? Queue;
        public ITimer? QueueTimer;
        public Action? OnLeaseWaiting;
        public bool IsPs5 => Site.Kind == SiteKind.PS5;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private bool _disposed;

    public event Action? QueuesChanged;

    public IReadOnlyList<(Site Site, TransferQueue Queue)> Queues
    {
        get { lock (_gate) return _entries.Values.Where(e => e.Queue != null).Select(e => (e.Site, e.Queue!)).ToList(); }
    }

    /// <summary>True while the site's AI connection is open (for list_sites).</summary>
    public bool IsConnected(Guid siteId)
    {
        lock (_gate) return _entries.TryGetValue(siteId, out var e) && e.Connection is { IsConnected: true };
    }

    private Entry EntryFor(Site s)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(s.Id, out var e)) { e.Site = s; return e; }
            e = _entries[s.Id] = new Entry(s);
            if (e.IsPs5)
            {
                e.OnLeaseWaiting = () => _ = LetGoForWaiterAsync(e);
                leases.Get(s.Id).Waiting += e.OnLeaseWaiting;
            }
            return e;
        }
    }

    /// <summary>Runs <paramref name="work"/> on the site's AI connection (opened if needed; one call at a time per
    /// site). <paramref name="who"/> is the AI label shown as the PS5's holder ("AI helper: claude.exe").</summary>
    public async Task<T> UseAsync<T>(Site site, Func<IRemoteFileSystem, Task<T>> work, CancellationToken ct, string? who = null)
    {
        var e = EntryFor(site);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, e.Life.Token);
        var token = linked.Token;
        await e.Gate.WaitAsync(token);
        try
        {
            e.ConnectionTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (e.IsPs5 && e.Held == null) e.Held = await leases.Get(site.Id).AcquireAsync(HolderText(who), token);
            else e.Held?.Rename(HolderText(who));
            if (e.Connection is not { IsConnected: true })
            {
                await SafeDisposeAsync(e.Connection);
                e.Connection = null;
                var fresh = factory(Current(e));
                try { await fresh.ConnectAsync(token); }
                catch
                {
                    await SafeDisposeAsync(fresh); // a half-open PS5 connection would hold ftpsrv's only session
                    throw;
                }
                e.Connection = fresh;
            }
            try { return await work(e.Connection); }
            catch
            {
                // Cancelled or failed mid-command: the connection's state is unknown. Start clean next time.
                await CloseAsync(e);
                throw;
            }
        }
        finally
        {
            if (e.Held != null && leases.Get(site.Id).HasWaiters) await CloseAsync(e);
            else if (e.Connection != null) ArmConnectionTimer(e);
            e.Gate.Release();
        }
    }

    /// <summary>The site as saved now: one that was deleted or is no longer an AI site is never connected to.</summary>
    private ConnectionProfile Current(Entry e)
    {
        if (site(e.Site.Id) is not { AiEnabled: true } now) throw new AiRefusedException(AiText.OutsideReach);
        e.Site = now;
        return profile(now);
    }

    private static string HolderText(string? who) => who is { Length: > 0 } ? $"AI helper: {who}" : "AI helper";

    private void ArmConnectionTimer(Entry e)
    {
        e.ConnectionTimer ??= time.CreateTimer(_ => _ = CloseIfIdleAsync(e), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        e.ConnectionTimer.Change(Idle, Timeout.InfiniteTimeSpan);
    }

    private async Task CloseIfIdleAsync(Entry e)
    {
        if (!await e.Gate.WaitAsync(0)) return; // in use: its end re-arms the timer
        try { await CloseAsync(e); }
        finally { e.Gate.Release(); }
    }

    /// <summary>Someone waits for the PS5: let go once the current call (if any) ends.</summary>
    private async Task LetGoForWaiterAsync(Entry e)
    {
        try
        {
            await e.Gate.WaitAsync(e.Life.Token);
            try { if (e.Held != null && leases.Get(e.Site.Id).HasWaiters) await CloseAsync(e); }
            finally { e.Gate.Release(); }
        }
        catch (OperationCanceledException) { /* the site was dropped: closed already */ }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Closes the connection, then gives the lease back. Caller holds <see cref="Entry.Gate"/>.</summary>
    private static async Task CloseAsync(Entry e)
    {
        e.ConnectionTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        await SafeDisposeAsync(e.Connection);
        e.Connection = null;
        var held = e.Held;
        e.Held = null;
        if (held != null) await held.DisposeAsync();
    }

    /// <summary>The site's AI queue, opened on first use.</summary>
    public TransferQueue QueueFor(Site s)
    {
        var e = EntryFor(s);
        var created = false;
        TransferQueue queue;
        lock (_gate)
        {
            if (e.Queue == null)
            {
                var id = s.Id;
                e.Queue = new TransferQueue(() => factory(Current(e)), 1, ConflictAction.Ask, time, aiLocal,
                    e.IsPs5 ? (item, ct) => Ps5GateAsync(id, item, ct) : null,
                    locks,
                    item => item.Direction == TransferDirection.Upload ? DestinationKey.Remote(id, item.RemotePath) : DestinationKey.Local(item.LocalPath),
                    // AI items take their lock before the popup (busy = refused); this only covers an item enqueued without one.
                    new DestinationHolder("an AI helper", () => { }));
                e.Queue.ItemSettled += _ => ArmQueueTimer(e);
                e.QueueTimer = time.CreateTimer(_ => _ = RemoveIfIdleAsync(e), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                created = true;
            }
            e.QueueTimer!.Change(Idle, Timeout.InfiniteTimeSpan); // a caller about to enqueue gets a full Idle
            queue = e.Queue;
        }
        if (created) QueuesChanged?.Invoke();
        return queue;
    }

    private void ArmQueueTimer(Entry e)
    {
        lock (_gate) e.QueueTimer?.Change(Idle, Timeout.InfiniteTimeSpan);
    }

    private static bool Active(TransferItem i) =>
        i.State is TransferState.Queued or TransferState.Running or TransferState.Paused or TransferState.NeedsDecision;

    private async Task RemoveIfIdleAsync(Entry e)
    {
        TransferQueue? gone;
        lock (_gate)
        {
            if (e.Queue == null || e.Queue.Snapshot().Any(Active)) return; // the next settle re-arms
            gone = e.Queue;
            e.Queue = null;
            e.QueueTimer?.Dispose();
            e.QueueTimer = null;
        }
        QueuesChanged?.Invoke();
        await gone.DisposeAsync();
    }

    private async ValueTask<IItemLease> Ps5GateAsync(Guid siteId, TransferItem item, CancellationToken ct) =>
        new LeaseItemLease(await leases.Get(siteId).AcquireAsync(HolderText(item.AskedBy) + $" — {item.Name}", ct));

    private sealed class LeaseItemLease(LeaseHandle handle) : IItemLease
    {
        public Task<string?> UnavailableReasonAsync(CancellationToken ct) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => handle.DisposeAsync();
    }

    /// <summary>The site is no longer an AI site (or was deleted): cancel its AI items, close, forget it.</summary>
    public async Task DropSiteAsync(Guid siteId)
    {
        Entry? e;
        lock (_gate)
        {
            if (!_entries.Remove(siteId, out e)) return;
        }
        await ShutAsync(e);
        QueuesChanged?.Invoke();
    }

    /// <summary>The kill switch: every AI item cancelled, every AI connection closed.</summary>
    public async Task CancelAllAsync()
    {
        List<Entry> all;
        lock (_gate)
        {
            all = _entries.Values.ToList();
            _entries.Clear();
        }
        foreach (var e in all) await ShutAsync(e);
        if (all.Count > 0) QueuesChanged?.Invoke();
    }

    private async Task ShutAsync(Entry e)
    {
        await e.Life.CancelAsync();
        if (e.OnLeaseWaiting != null) leases.Get(e.Site.Id).Waiting -= e.OnLeaseWaiting;
        TransferQueue? q;
        lock (_gate)
        {
            q = e.Queue;
            e.Queue = null;
            e.QueueTimer?.Dispose();
            e.QueueTimer = null;
        }
        if (q != null)
        {
            foreach (var item in q.Snapshot().Where(Active)) q.Cancel(item.Id);
            await q.DisposeAsync(); // waits for the running item to stop (its .ferrypart is removed on cancel)
        }
        await e.Gate.WaitAsync(); // an in-flight call has been cancelled through Life; wait for it to finish
        try
        {
            await CloseAsync(e);
            e.ConnectionTimer?.Dispose();
        }
        finally { e.Gate.Release(); }
    }

    private static async Task SafeDisposeAsync(IRemoteFileSystem? r)
    {
        if (r == null) return;
        try { await r.DisposeAsync(); }
        catch (Exception) { /* closing a dead connection may throw; it's gone either way */ }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await CancelAllAsync();
    }
}
