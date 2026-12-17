namespace Ferry.Core.Push;

/// <summary>Who holds a site's connection right now, e.g. "pushing game.pkg" at 34 %.</summary>
public sealed record LeaseHolder(string What, int? Percent);

/// <summary>
/// The right to use a site's one connection (a PS5's ftpsrv serves one client at a time). Push, Browse listing and
/// Browse transfers each take it per operation and give it back when done; waiters are served first come, first
/// served. Always release with <c>await using</c> so every path (exception, cancel, shutdown) gives it back.
/// </summary>
public sealed class SiteLease
{
    private sealed record Waiter(TaskCompletionSource<LeaseHandle> Done, string What);

    private readonly Lock _gate = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private LeaseHandle? _current;
    private LeaseHolder? _holder;

    /// <summary>The current holder, or null when the connection is free.</summary>
    public LeaseHolder? Holder { get { lock (_gate) return _holder; } }

    /// <summary>Raised (on any thread) when the holder or its progress changes.</summary>
    public event Action? Changed;

    /// <summary>Raised (on any thread, outside the lock) when someone starts waiting: a holder that keeps the
    /// connection open between its own operations (Browse) lets go now.</summary>
    public event Action? Waiting;

    public bool HasWaiters { get { lock (_gate) return _waiters.Count > 0; } }

    public Task<LeaseHandle> AcquireAsync(string what, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Waiter waiter;
        LeaseHandle? free = null;
        lock (_gate)
        {
            if (_current == null)
            {
                free = _current = new LeaseHandle(this);
                _holder = new LeaseHolder(what, null);
                waiter = null!;
            }
            else
            {
                waiter = new Waiter(new TaskCompletionSource<LeaseHandle>(TaskCreationOptions.RunContinuationsAsynchronously), what);
                var node = _waiters.AddLast(waiter);
                if (ct.CanBeCanceled)
                {
                    var reg = ct.Register(() =>
                    {
                        lock (_gate)
                        {
                            if (node.List == null) return; // the lease was already handed to this waiter
                            _waiters.Remove(node);
                        }
                        waiter.Done.TrySetCanceled(ct);
                    });
                    waiter.Done.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
                }
            }
        }
        if (free != null)
        {
            RaiseChanged(); // outside the lock: handlers may read Holder
            return Task.FromResult(free);
        }
        try { Waiting?.Invoke(); } catch (Exception) { /* a listener's bug must not break the waiter */ }
        return waiter.Done.Task;
    }

    internal void Release(LeaseHandle handle)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_current, handle)) return;
            _current = null;
            _holder = null;
            if (_waiters.First is { } first)
            {
                _waiters.RemoveFirst(); // removed under the lock, so its cancel callback can no longer cancel it
                _current = new LeaseHandle(this);
                _holder = new LeaseHolder(first.Value.What, null);
                first.Value.Done.TrySetResult(_current);
            }
        }
        RaiseChanged();
    }

    internal void Update(LeaseHandle handle, string? what, int? percent)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_current, handle) || _holder == null) return;
            _holder = new LeaseHolder(what ?? _holder.What, percent ?? _holder.Percent);
        }
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();
}

/// <summary>A held lease. Dispose gives it back (a second dispose does nothing).</summary>
public sealed class LeaseHandle : IAsyncDisposable
{
    private readonly SiteLease _lease;
    private int _released;

    internal LeaseHandle(SiteLease lease) => _lease = lease;

    /// <summary>Progress of the current operation, 0-100, shown to whoever waits.</summary>
    public void Report(int percent) { if (Volatile.Read(ref _released) == 0) _lease.Update(this, null, Math.Clamp(percent, 0, 100)); }

    /// <summary>What the holder is doing now (e.g. the next file of a push).</summary>
    public void Rename(string what) { if (Volatile.Read(ref _released) == 0) _lease.Update(this, what, null); }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) _lease.Release(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>One lease per site for the whole process: every user of a site's connection asks here.</summary>
public sealed class SiteLeaseRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, SiteLease> _leases = new();

    public SiteLease Get(Guid siteId)
    {
        lock (_gate)
        {
            if (!_leases.TryGetValue(siteId, out var lease)) _leases[siteId] = lease = new SiteLease();
            return lease;
        }
    }
}
