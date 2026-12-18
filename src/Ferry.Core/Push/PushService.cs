using System.ComponentModel;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.Core.Push;

/// <summary>
/// Pushes one PS5 site's ready staged files to the console, one at a time over the site's single connection
/// (<see cref="SiteLease"/>, shared with Browse). Each item enters through a gate that takes the lease and runs the
/// ~2 s greeting preflight; an offline or silent console pauses the items (no attempts used) and is re-checked after
/// 10 s, 30 s, then every 60 s. Login refused and target-folder problems stop or pause Push for the site instead of
/// looping. What was sent, skipped, asked or is in progress is kept per file version in the <see cref="PushRecord"/>,
/// which decides resume (only Ferry's own interrupted version), overwrite (Ferry's earlier version) or asking.
/// </summary>
public sealed class PushService : IAsyncDisposable
{
    public static readonly IReadOnlyList<TimeSpan> OfflineSchedule = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];
    public static readonly TimeSpan RescanEvery = TimeSpan.FromSeconds(60);
    public const string OfflineText = "PS5 offline";
    public const string NotAnsweringText = "PS5 not answering (busy?)";

    private sealed class Tracked(TransferItem item, StagedFile file)
    {
        public readonly TransferItem Item = item;
        public readonly StagedFile File = file;
        public LeaseHandle? Handle;
        public int Percent = -1;
    }

    private readonly Site _site;
    private readonly ConnectionProfile _profile;
    private readonly SiteLease _lease;
    private readonly PushRecord _record;
    private readonly StagingScanner _scanner;
    private readonly TimeProvider _time;
    private readonly Func<string, int, CancellationToken, Task<PreflightResult>> _preflight;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Tracked> _byRel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, Tracked> _byId = [];
    private readonly HashSet<Guid> _gateRefused = [];
    private readonly List<Guid> _offline = []; // paused because the PS5 isn't there, oldest first
    private readonly HashSet<Guid> _configFailed = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _stop = new();

    private bool _enabled;
    private PushStatus? _problem; // LoginRefused or TargetProblem
    private string _problemText = "";
    private string _offlineReason = OfflineText;
    private int _backoff = -1;
    private DateTimeOffset _nextRecheck;
    private Guid? _recheckId;
    private bool _resetBackoff;
    private PushStatus _status;
    private string _statusText = "";
    private Task? _loop;
    private FileSystemWatcher? _watcher;
    private int _disposed;

    public PushService(Site site, ConnectionProfile profile, SiteLease lease, PushRecord record, StagingScanner scanner,
        TimeProvider time, Func<ConnectionProfile, IRemoteFileSystem>? remoteFactory = null,
        Func<string, int, CancellationToken, Task<PreflightResult>>? preflight = null, Ai.DestinationLocks? locks = null)
    {
        _site = site;
        _profile = profile;
        _lease = lease;
        _record = record;
        _scanner = scanner;
        _time = time;
        _preflight = preflight ?? ((host, port, ct) => Ps5Preflight.CheckAsync(host, port, time, ct));
        var factory = remoteFactory ?? (p => RemoteFactory.Create(p, RefuseUnknown.Instance));
        // Push shares the destination locks with Browse and AI helpers: a PS5 file an AI is writing waits, and vice versa.
        Queue = new TransferQueue(() => new PushRemote(factory(profile)), 1, ConflictAction.Ask, time, gate: GateAsync,
            locks: locks, keyOf: locks == null ? null : item => Ai.DestinationKey.Remote(site.Id, item.RemotePath),
            owner: new Ai.DestinationHolder("Push", () => { }));
        Queue.ItemSettled += OnSettled;
        Queue.TargetWriteStarted += OnTargetWriteStarted;
        _enabled = site.PushEnabled;
        (_status, _statusText) = Compute();
    }

    /// <summary>This site's push items (the Queue page shows them as "Push → PS5 name").</summary>
    public TransferQueue Queue { get; }
    public Site Site => _site;
    public PushStatus Status { get { lock (_lock) return _status; } }
    public string StatusText { get { lock (_lock) return _statusText; } }
    /// <summary>Files queued for the PS5 and not being sent right now.</summary>
    public int Waiting { get { lock (_lock) return CountWaiting(); } }
    /// <summary>Incomplete uploads to Ferry's server waiting to finish (or for Push anyway).</summary>
    public IReadOnlyList<StagedFile> Held => Volatile.Read(ref _held);
    // Worked out on the service's own loop (it walks the staging folder); readers — the UI — get this copy.
    private IReadOnlyList<StagedFile> _held = [];

    /// <summary>Status, waiting count, progress or held files changed.</summary>
    public event Action? Changed;
    /// <summary>One line per change of push state (never per retry or re-check).</summary>
    public event Action<string>? Log;

    public void Start()
    {
        try
        {
            Directory.CreateDirectory(_scanner.Root);
            _watcher = new FileSystemWatcher(_scanner.Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            _watcher.Created += (_, _) => Signal();
            _watcher.Changed += (_, _) => Signal();
            _watcher.Renamed += (_, _) => Signal();
            _watcher.Deleted += (_, _) => Signal();
            _watcher.Error += (_, _) => Signal();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _watcher?.Dispose();
            _watcher = null; // the 60 s rescan still finds files
        }
        _scanner.RetryEarlierFailures(); // a failure from an earlier run is tried once more and shows again
        _loop = Task.Run(() => LoopAsync(_stop.Token));
    }

    public async Task SetEnabledAsync(bool on)
    {
        List<Guid> ids;
        lock (_lock)
        {
            _enabled = on;
            if (on) { _problem = null; _backoff = -1; _recheckId = null; }
            _offline.Clear();
            ids = _byId.Keys.ToList();
        }
        if (on)
        {
            List<Guid> failed;
            lock (_lock) { failed = _configFailed.ToList(); _configFailed.Clear(); }
            foreach (var id in failed) Queue.Retry(id);
            foreach (var id in ids) Queue.Resume(id); // paused by Push off or offline
        }
        else
        {
            foreach (var id in ids) Queue.Pause(id);
            // The running item stops at once; wait for it to close its connection and hand back the lease.
            for (var i = 0; i < 1000 && IsAnyRunning(); i++) await Task.Delay(10);
        }
        UpdateStatus();
        Signal();
    }

    /// <summary>The owner's "Rescan now": look at the staging folder now, re-check an offline PS5 now, and retry a
    /// target-folder problem.</summary>
    public void RescanNow()
    {
        List<Guid> retry = [], resume = [];
        lock (_lock)
        {
            if (_problem == PushStatus.TargetProblem)
            {
                _problem = null;
                retry = _configFailed.ToList();
                _configFailed.Clear();
                resume = _byId.Keys.ToList();
            }
            _nextRecheck = _time.GetUtcNow();
            PruneOffline();
        }
        foreach (var id in retry) Queue.Retry(id);
        foreach (var id in resume) Queue.Resume(id);
        UpdateStatus();
        Signal();
    }

    public void PushAnyway(string rel)
    {
        _scanner.PushAnyway(rel);
        Signal();
    }

    /// <summary>The owner's Cancel on a push row: this version of the file is not pushed again (until it changes).</summary>
    public void Cancel(Guid itemId)
    {
        Queue.Cancel(itemId);
        Tracked? t;
        lock (_lock)
        {
            _byId.TryGetValue(itemId, out t);
            _offline.Remove(itemId);
            if (_recheckId == itemId) _recheckId = null;
        }
        // A waiting item is cancelled without passing through the worker, so no "settled" event saves the mark.
        if (t is { Item.State: TransferState.Cancelled })
        {
            try { SaveMark(t.File, PushMark.Cancelled, null); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke($"{_site.Name}: could not save the push record ({e.Message})");
            }
        }
        UpdateStatus();
        Signal();
    }

    /// <summary>Overwrite or Skip for a file the PS5 already has (different, not Ferry's).</summary>
    public void Resolve(Guid itemId, ConflictAction overwriteOrSkip)
    {
        if (overwriteOrSkip is not (ConflictAction.Overwrite or ConflictAction.Skip)) return;
        Queue.Resolve(itemId, overwriteOrSkip);
        UpdateStatus();
    }

    /// <summary>Hook for Ferry's FTP server: uploads into this site's staging folder.</summary>
    public void OnServerWrite(FileWriteEvent e)
    {
        _scanner.OnServerWrite(e);
        Signal(); // the loop looks again (and updates Held, then raises Changed)
    }

    // ---------------------------------------------------------------- loop

    private void Signal()
    {
        try { _signal.Release(); } catch (ObjectDisposedException) { }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try { wait = Tick(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { wait = RescanEvery; }
            try
            {
                using var timer = new CancellationTokenSource(wait, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
                await _signal.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* tick */ }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            while (_signal.CurrentCount > 0) _signal.Wait(0);
        }
    }

    private TimeSpan Tick()
    {
        Volatile.Write(ref _held, _scanner.Held());
        bool active;
        lock (_lock) active = _enabled && _problem == null;
        if (!active) { UpdateStatus(); return RescanEvery; }

        foreach (var file in _scanner.Ready()) EnqueueIfNew(file);

        var now = _time.GetUtcNow();
        var wait = RescanEvery;
        Guid? recheck = null;
        lock (_lock)
        {
            PruneOffline();
            if (_offline.Count > 0)
            {
                if (_recheckId == null && now >= _nextRecheck)
                {
                    recheck = _recheckId = _offline[0];
                }
                else if (_recheckId == null)
                {
                    wait = Min(wait, _nextRecheck - now);
                }
            }
        }
        if (recheck is { } id) Queue.Resume(id);
        if (_scanner.Pending > 0) wait = Min(wait, StagingScanner.StableFor);
        UpdateStatus();
        return wait < TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(10) : wait;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>Drops waiting items that ended some other way (cancelled, removed, finished), and a re-check item that
    /// is no longer on its way, so the offline schedule can't stall on them. Call holding <c>_lock</c>.</summary>
    private void PruneOffline()
    {
        bool InFlight(Guid id) => _byId.TryGetValue(id, out var t) && t.Item.State is TransferState.Queued or TransferState.Running;
        if (_recheckId is { } r && !InFlight(r)) _recheckId = null;
        _offline.RemoveAll(id => id != _recheckId && !(_byId.TryGetValue(id, out var t) && t.Item.State == TransferState.Paused));
    }

    private void EnqueueIfNew(StagedFile file)
    {
        lock (_lock)
            if (_byRel.TryGetValue(file.RelativePath, out var existing) && !IsFinal(existing.Item.State)) return;
        var remote = _site.PushTarget.TrimEnd('/') + "/" + file.RelativePath;
        Queue.EnqueueUpload(file.FullPath, remote, item => Configure(item, file));
    }

    private static bool IsFinal(TransferState s) =>
        s is TransferState.Completed or TransferState.Skipped or TransferState.Failed or TransferState.Cancelled;

    /// <summary>Who owns a file of the same name on the PS5 decides what may happen to it.</summary>
    private void Configure(TransferItem item, StagedFile file)
    {
        // Only an entry for this same place (host, port, folder) proves the PS5's copy is Ferry's: after "Push to" or
        // the host changed, a file of that name there is someone else's.
        bool Here(PushEntry e) => e.Target == null || string.Equals(e.Target, TargetKey, StringComparison.Ordinal);
        var exact = _record.GetVersion(file.RelativePath, file.Size, file.LastWriteUtc);
        if (exact is { Mark: PushMark.InProgress } && Here(exact))
            item.TargetStarted = true; // Ferry's own interrupted push of this exact version: resume
        else if (exact == null && _record.Get(file.RelativePath) is { Mark: PushMark.Sent or PushMark.InProgress } earlier && Here(earlier))
            item.Conflict = ConflictAction.Overwrite; // Ferry's earlier version: send from 0
        else
        {
            item.Conflict = ConflictAction.Ask; // origin unknown: same size counts as there, else the owner decides
            item.SameSizeIsDone = true;
        }
        item.VerifyReadBack = _site.PushVerifyReadBack;
        item.TotalBytes = file.Size; // shown while it waits (the queue sets it again when it starts)
        var t = new Tracked(item, file);
        item.PropertyChanged += (_, e) => OnProgress(t, e);
        lock (_lock)
        {
            _byRel[file.RelativePath] = t;
            _byId[item.Id] = t;
            if (_offline.Count > 0) _resetBackoff = true; // a new file while offline: back to 10 s
        }
    }

    private void OnProgress(Tracked t, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(TransferItem.TransferredBytes) or nameof(TransferItem.State))) return;
        var total = t.Item.TotalBytes;
        var percent = total > 0 ? (int)Math.Clamp(t.Item.TransferredBytes * 100 / total, 0, 100) : 0;
        if (percent == t.Percent && e.PropertyName != nameof(TransferItem.State)) return;
        t.Percent = percent;
        t.Handle?.Report(percent);
        UpdateStatus();
    }

    // ---------------------------------------------------------------- gate

    private async ValueTask<IItemLease> GateAsync(TransferItem item, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_offline.Count > 0 && _recheckId != item.Id)
            {
                // Known offline: wait for the scheduled re-check instead of knocking again.
                _gateRefused.Add(item.Id);
                throw new SiteUnavailableException(_offlineReason);
            }
        }
        var handle = await _lease.AcquireAsync($"pushing {item.Name}", ct);
        lock (_lock)
            if (_byId.TryGetValue(item.Id, out var held)) held.Handle = handle;
        try
        {
            if (await CheckAsync(item.Id, ct) is { } reason) throw new SiteUnavailableException(reason);
            List<Guid> resume;
            lock (_lock)
            {
                _backoff = -1;
                _recheckId = null;
                resume = _offline.Where(id => id != item.Id).ToList();
                _offline.Clear();
            }
            foreach (var id in resume) Queue.Resume(id); // the PS5 is back: everything waiting goes
            return new ItemLease(this, item, handle);
        }
        catch
        {
            lock (_lock)
                if (_byId.TryGetValue(item.Id, out var held)) held.Handle = null;
            await handle.DisposeAsync();
            throw;
        }
    }

    /// <returns>null when the PS5 greeted; otherwise why it can't be used now.</returns>
    private async Task<string?> CheckAsync(Guid itemId, CancellationToken ct)
    {
        var result = await _preflight(_profile.Host, _profile.Port, ct);
        if (result == PreflightResult.Online) return null;
        var reason = result == PreflightResult.Offline ? OfflineText : NotAnsweringText;
        lock (_lock)
        {
            _offlineReason = reason;
            _gateRefused.Add(itemId);
        }
        return reason;
    }

    private sealed class ItemLease(PushService owner, TransferItem item, LeaseHandle handle) : IItemLease
    {
        public Task<string?> UnavailableReasonAsync(CancellationToken ct) => owner.CheckAsync(item.Id, ct);

        public ValueTask DisposeAsync()
        {
            lock (owner._lock)
                if (owner._byId.TryGetValue(item.Id, out var t)) t.Handle = null;
            return handle.DisposeAsync();
        }

        /// <summary>Keeps the PS5 (lease and connection) for the next staged file — but never while someone, e.g.
        /// Browse, waits for it: then this file's end is where they get their turn.</summary>
        public IItemLease? ContinueWith(TransferItem next)
        {
            lock (owner._lock)
            {
                if (owner._lease.HasWaiters || !owner._enabled || owner._problem != null || owner._offline.Count > 0) return null;
                if (!owner._byId.TryGetValue(next.Id, out var nt)) return null;
                if (owner._byId.TryGetValue(item.Id, out var t)) t.Handle = null;
                nt.Handle = handle;
            }
            handle.Rename($"pushing {next.Name}");
            handle.Report(0);
            return new ItemLease(owner, next, handle);
        }
    }

    // ---------------------------------------------------------------- results

    private void OnTargetWriteStarted(TransferItem item)
    {
        Tracked? t;
        lock (_lock) _byId.TryGetValue(item.Id, out t);
        if (t == null) return;
        SaveMark(t.File, PushMark.InProgress, null);
    }

    private void OnSettled(TransferItem item)
    {
        Tracked? t;
        lock (_lock) _byId.TryGetValue(item.Id, out t);
        if (t == null) return;
        var rel = t.File.RelativePath;
        try
        {
            switch (item.State)
            {
                case TransferState.Completed:
                    // Marks the version this item was queued for. If the staged file changed meanwhile, its new
                    // version has no mark, so it is pushed again (overwriting Ferry's own copy).
                    SaveMark(t.File, PushMark.Sent, item.VerifyReadBack ? "verified by reading back" : "size checked");
                    break;
                case TransferState.Skipped:
                    SaveMark(t.File, item.AlreadyThere ? PushMark.Sent : PushMark.Skipped, item.AlreadyThere ? "already there" : "skipped");
                    break;
                case TransferState.NeedsDecision:
                    SaveMark(t.File, PushMark.Asked, $"PS5 already has a different {item.Name} — choose");
                    break;
                case TransferState.Cancelled:
                    SaveMark(t.File, PushMark.Cancelled, null);
                    break;
                case TransferState.Failed:
                    OnFailed(item, t);
                    break;
                case TransferState.Paused:
                    OnPaused(item);
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"{_site.Name}: could not save the push record ({e.Message})");
        }
        UpdateStatus();
        Signal();
    }

    private void OnFailed(TransferItem item, Tracked t)
    {
        var rel = t.File.RelativePath;
        if (item.Failure is LoginRefusedException or TargetFolderProblemException)
        {
            var login = item.Failure is LoginRefusedException;
            List<Guid> others;
            lock (_lock)
            {
                _problem = login ? PushStatus.LoginRefused : PushStatus.TargetProblem;
                _problemText = login ? "Login refused — check the site" : Capitalize(item.Failure.Message);
                _configFailed.Add(item.Id);
                others = _byId.Keys.Where(id => id != item.Id).ToList();
            }
            foreach (var id in others) Queue.Pause(id); // no loop: nothing else tries until the owner acts
            return;
        }
        if (!File.Exists(t.File.FullPath))
        {
            // Deleted from staging while it waited: nothing to report.
            _record.Remove(rel);
            _record.Save();
            Queue.Forget(item.Id);
            lock (_lock)
            {
                _byId.Remove(item.Id);
                if (_byRel.TryGetValue(rel, out var cur) && cur == t) _byRel.Remove(rel);
            }
            return;
        }
        SaveMark(t.File, PushMark.Failed, item.Error);
    }

    private void OnPaused(TransferItem item)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var wasRecheck = _recheckId == item.Id;
            if (wasRecheck) _recheckId = null;
            if (!_gateRefused.Remove(item.Id))
            {
                _offline.Remove(item.Id); // paused by the owner, Push off or shutdown: not waiting for the PS5
                return;
            }
            if (!_enabled || _problem != null) return;
            var first = _offline.Count == 0;
            if (!_offline.Contains(item.Id)) _offline.Add(item.Id);
            if (wasRecheck && !_resetBackoff)
            {
                _backoff = Math.Min(_backoff + 1, OfflineSchedule.Count - 1);
                _nextRecheck = now + OfflineSchedule[_backoff];
            }
            else if (first || _resetBackoff)
            {
                _backoff = 0;
                _nextRecheck = now + OfflineSchedule[0];
            }
            _resetBackoff = false;
        }
    }

    /// <summary>Where this service pushes: "host:port/folder".</summary>
    private string TargetKey => $"{_profile.Host}:{_profile.Port}{_site.PushTarget}";

    private void SaveMark(StagedFile f, PushMark mark, string? note)
    {
        _record.Set(new PushEntry(f.RelativePath, f.Size, f.LastWriteUtc, mark, _time.GetUtcNow(), note, TargetKey));
        _record.Save();
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // ---------------------------------------------------------------- status

    private bool IsAnyRunning()
    {
        lock (_lock) return _byId.Values.Any(t => t.Item.State == TransferState.Running || t.Handle != null);
    }

    private int CountWaiting() =>
        _byId.Values.Count(t => t.Item.State is TransferState.Queued || (t.Item.State == TransferState.Paused && _offline.Contains(t.Item.Id)));

    private (PushStatus, string) Compute()
    {
        if (_problem is { } p) return (p, _problemText);
        if (!_enabled) return (PushStatus.Off, "Push off");
        var waiting = CountWaiting();
        if (_offline.Count > 0)
        {
            var status = _offlineReason == OfflineText ? PushStatus.Offline : PushStatus.NotAnswering;
            return (status, $"{_offlineReason} — {waiting} waiting");
        }
        var running = _byId.Values.FirstOrDefault(t => t.Item.State == TransferState.Running);
        if (running != null)
        {
            var text = $"pushing {running.Item.Name} {Math.Max(0, running.Percent)}%";
            return (PushStatus.Pushing, waiting > 0 ? $"{waiting} waiting · {text}" : text);
        }
        var asked = _byId.Values.Count(t => t.Item.State == TransferState.NeedsDecision);
        var failed = _byId.Values.Count(t => t.Item.State == TransferState.Failed);
        var paused = _byId.Values.Count(t => t.Item.State == TransferState.Paused && !_offline.Contains(t.Item.Id));
        // Never "All sent" while something failed, waits for a choice, or was paused by hand.
        List<string> parts = [];
        if (waiting > 0) parts.Add($"{waiting} waiting");
        if (failed > 0) parts.Add($"{failed} failed");
        if (paused > 0) parts.Add($"{paused} paused");
        if (asked > 0) parts.Add($"{asked} to choose");
        var allSent = parts.Count == 0 ? "All sent" : string.Join(" · ", parts);
        // Items only queued (passing the gate) keep the previous state so a re-check doesn't flap the log.
        var keep = waiting > 0 && _status is PushStatus.Pushing or PushStatus.Offline or PushStatus.NotAnswering ? _status : PushStatus.AllSent;
        return (keep, keep == PushStatus.AllSent ? allSent : _statusText);
    }

    private void UpdateStatus()
    {
        string? log = null;
        var notAnswering = false;
        lock (_lock)
        {
            var (status, text) = Compute();
            notAnswering = status == PushStatus.NotAnswering;
            if (status != _status)
            {
                log = status switch
                {
                    PushStatus.Pushing => $"{_site.Name}: pushing to the PS5",
                    PushStatus.AllSent => $"{_site.Name}: all sent",
                    _ => $"{_site.Name}: {text}",
                };
            }
            _status = status;
            _statusText = text;
        }
        if (log != null && notAnswering)
        {
            // Who has ftpsrv's one session? If it's this PC, say so (the preflight's own connection is closed by now).
            var others = Ps5Preflight.OtherConnections(_profile.Host, _profile.Port);
            if (others > 0) log += $" — {others} other {(others == 1 ? "connection" : "connections")} from this PC to it";
        }
        if (log != null) Log?.Invoke(log);
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync();
        _watcher?.Dispose();
        await Queue.DisposeAsync(); // pauses the running item: its connection closes and the lease is released
        if (_loop != null) try { await _loop; } catch (OperationCanceledException) { }
        _stop.Dispose();
        _signal.Dispose();
    }

    /// <summary>Push runs unattended: an unknown certificate is never accepted without the owner.</summary>
    private sealed class RefuseUnknown : ICertificateTrust
    {
        public static readonly RefuseUnknown Instance = new();
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(false);
    }
}
