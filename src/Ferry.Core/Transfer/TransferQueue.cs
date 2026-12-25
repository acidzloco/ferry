using Ferry.Core.Storage;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Threading.Channels;
using Ferry.Core.Remote;

namespace Ferry.Core.Transfer;

/// <summary>
/// Moves files between local disk and a remote, N at a time. Each worker owns one connection.
/// Downloads go to "&lt;name&gt;.ferrypart" and are renamed when complete. Failed attempts are retried
/// with backoff (1, 2, 4, 8 s) up to 5 attempts, resuming where the data stopped.
/// Ferry only resumes data it wrote itself; a target that already existed is handled by the item's
/// <see cref="ConflictAction"/> (default Ask → <see cref="TransferState.NeedsDecision"/>).
/// </summary>
public sealed class TransferQueue : IAsyncDisposable
{
    public const string PartSuffix = ".ferrypart";
    private const int MaxAttempts = 5;
    private const int BufferSize = 256 * 1024;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(3);

    private readonly Func<IRemoteFileSystem> _remoteFactory;
    private readonly ConflictAction _defaultConflict;
    private readonly TimeProvider _time;
    private readonly Channel<TransferItem> _channel = Channel.CreateUnbounded<TransferItem>();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<Guid, Control> _running = new();
    private readonly Task[] _workers;
    private readonly Lock _itemsLock = new();
    private readonly IFileSystem _local;
    private readonly ItemGate? _gate;
    private readonly Ai.DestinationLocks? _locks;
    private readonly Func<TransferItem, Ai.DestinationKey>? _keyOf;
    private readonly Ai.DestinationHolder _lockHolder;

    /// <summary>An item left Queued/Running for good or for now: Completed, Failed, Skipped, Cancelled, Paused or
    /// NeedsDecision. Raised on a worker thread after the item's connection and gate were released — or handed on to
    /// the next ready item (<see cref="IItemLease.ContinueWith"/>).</summary>
    public event Action<TransferItem>? ItemSettled;
    /// <summary>The item's first write to the remote target succeeded (from then on, data there is Ferry's own).</summary>
    public event Action<TransferItem>? TargetWriteStarted;

    private readonly EventPump<TransferReport> _reports = new();

    /// <summary>A file reached the end of its run (same moment as <see cref="ItemSettled"/>), as a small report for
    /// the Logbook. Delivered on a background loop: reports only, a slow or throwing listener never holds up the queue.</summary>
    public event Action<TransferReport>? TransferDone;

    private enum StopReason { None, Pause, Cancel }

    /// <summary>
    /// Per-item stop switch. Its CancellationTokenSource is never disposed: Pause/Cancel/Dispose on other
    /// threads may still hold it after the item finished (a CTS without timers needs no disposal).
    /// </summary>
    private sealed class Control
    {
        private readonly CancellationTokenSource _cts = new();
        public CancellationToken Token => _cts.Token;
        public volatile StopReason Reason;

        public void Stop(StopReason reason)
        {
            if (Reason == StopReason.None) Reason = reason;
            _cts.Cancel();
        }
    }

    /// <param name="gate">Optional per-item gate (e.g. a site's one-connection lease). With a gate every item opens its
    /// own connection and closes it before the gate is released, unless the lease hands itself on to the next item that
    /// is ready at once (<see cref="IItemLease.ContinueWith"/>): then that item goes on over the same connection.</param>
    public TransferQueue(Func<IRemoteFileSystem> remoteFactory, int parallelism,
        ConflictAction defaultConflict = ConflictAction.Ask, TimeProvider? time = null, IFileSystem? local = null,
        ItemGate? gate = null, Ai.DestinationLocks? locks = null, Func<TransferItem, Ai.DestinationKey>? keyOf = null,
        Ai.DestinationHolder? owner = null)
    {
        _gate = gate;
        _locks = keyOf == null ? null : locks;
        _keyOf = keyOf;
        _lockHolder = owner ?? new Ai.DestinationHolder("you", () => { });
        _local = local ?? LocalDiskFileSystem.Instance;
        if (parallelism < 1) throw new ArgumentOutOfRangeException(nameof(parallelism));
        _remoteFactory = remoteFactory;
        _defaultConflict = defaultConflict;
        _time = time ?? TimeProvider.System;
        _workers = Enumerable.Range(0, parallelism).Select(_ => Task.Run(WorkerAsync)).ToArray();
    }

    public ObservableCollection<TransferItem> Items { get; } = [];

    /// <param name="configure">Runs before the item is queued (e.g. its conflict rule or verify option).</param>
    public TransferItem EnqueueUpload(string localPath, string remotePath, Action<TransferItem>? configure = null)
    {
        var item = new TransferItem(TransferDirection.Upload, localPath, remotePath, _defaultConflict);
        configure?.Invoke(item);
        return Enqueue(item);
    }

    public TransferItem EnqueueDownload(string remotePath, string localPath, Action<TransferItem>? configure = null)
    {
        var item = new TransferItem(TransferDirection.Download, localPath, remotePath, _defaultConflict);
        configure?.Invoke(item);
        return Enqueue(item);
    }

    public async Task EnqueueFolderUploadAsync(string localDir, string remoteDir, CancellationToken ct)
    {
        await using var remote = _remoteFactory();
        await remote.ConnectAsync(ct);
        await EnqueueFolderUploadAsync(localDir, remoteDir, remote, ct);
    }

    /// <summary>Walks and creates the folders over <paramref name="remote"/> (an open connection the caller owns, e.g.
    /// the one a single-connection PS5 lends), then queues the files.</summary>
    public async Task EnqueueFolderUploadAsync(string localDir, string remoteDir, IRemoteFileSystem remote, CancellationToken ct)
    {
        await remote.CreateDirectoryAsync(remoteDir, ct);
        var pending = new Stack<(string Local, string Remote)>();
        pending.Push((localDir, remoteDir));
        while (pending.Count > 0)
        {
            var (l, r) = pending.Pop();
            foreach (var e in _local.List(l))
            {
                if (e.IsProtected) continue;
                var target = RemoteCombine(r, e.Name);
                if (e.IsFolder)
                {
                    await remote.CreateDirectoryAsync(target, ct);
                    pending.Push((e.Path, target));
                }
                else EnqueueUpload(e.Path, target);
            }
        }
    }

    public async Task EnqueueFolderDownloadAsync(string remoteDir, string localDir, CancellationToken ct)
    {
        await using var remote = _remoteFactory();
        await remote.ConnectAsync(ct);
        await EnqueueFolderDownloadAsync(remoteDir, localDir, remote, ct);
    }

    /// <summary>Lists the remote tree over <paramref name="remote"/> (an open connection the caller owns), then queues the files.</summary>
    public async Task EnqueueFolderDownloadAsync(string remoteDir, string localDir, IRemoteFileSystem remote, CancellationToken ct,
        ICollection<string>? skipped = null)
    {
        var pending = new Stack<(string Remote, string Local)>();
        pending.Push((remoteDir, localDir));
        while (pending.Count > 0)
        {
            var (r, l) = pending.Pop();
            _local.CreateFolder(l);
            foreach (var e in await remote.ListAsync(r, ct))
            {
                if (e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { skipped?.Add(e.Name); continue; } // cannot exist on this disk
                string local;
                try { local = _local.Combine(l, e.Name); }
                catch (UnauthorizedAccessException) { skipped?.Add(e.Name); continue; } // a name this storage refuses (':' on a phone)
                if (e.IsDirectory) pending.Push((RemoteCombine(r, e.Name), local));
                else EnqueueDownload(RemoteCombine(r, e.Name), local);
            }
        }
    }

    public void Pause(Guid id)
    {
        var item = Find(id);
        if (item == null) return;
        if (_running.TryGetValue(id, out var c)) c.Stop(StopReason.Pause);
        else if (item.State == TransferState.Queued) item.State = TransferState.Paused;
    }

    public void Resume(Guid id)
    {
        var item = Find(id);
        if (item is not { State: TransferState.Paused }) return;
        item.State = TransferState.Queued;
        _channel.Writer.TryWrite(item);
    }

    public void Cancel(Guid id)
    {
        var item = Find(id);
        if (item == null) return;
        if (_running.TryGetValue(id, out var c)) c.Stop(StopReason.Cancel);
        else if (item.State is TransferState.Queued or TransferState.Paused or TransferState.Failed or TransferState.NeedsDecision)
        {
            item.State = TransferState.Cancelled;
            DeletePart(item);
        }
    }

    /// <summary>Answer for an item in <see cref="TransferState.NeedsDecision"/>: Overwrite, Skip or Rename.</summary>
    public void Resolve(Guid id, ConflictAction action)
    {
        var item = Find(id);
        if (item is not { State: TransferState.NeedsDecision }) return;
        item.Conflict = action;
        item.Attempts = 0;
        item.Error = null;
        item.State = TransferState.Queued;
        _channel.Writer.TryWrite(item);
    }

    /// <summary>Runs one Failed item again from a fresh attempt count.</summary>
    public void Retry(Guid id)
    {
        var item = Find(id);
        if (item is not { State: TransferState.Failed }) return;
        item.Attempts = 0;
        item.Error = null;
        item.State = TransferState.Queued;
        _channel.Writer.TryWrite(item);
    }

    /// <summary>Removes one item that isn't running or queued (Completed, Failed, Skipped, Cancelled, Paused,
    /// NeedsDecision).</summary>
    public void Forget(Guid id)
    {
        TransferItem? item;
        lock (_itemsLock)
        {
            item = Items.FirstOrDefault(i => i.Id == id);
            if (item == null || item.State is TransferState.Running or TransferState.Queued || _running.ContainsKey(id)) return;
            Items.Remove(item);
        }
        item.ReleaseDestination(); // a forgotten Paused / NeedsDecision item never comes back for its target
    }

    public void RetryFailed()
    {
        foreach (var item in Snapshot().Where(i => i.State == TransferState.Failed))
        {
            item.Attempts = 0;
            item.Error = null;
            item.State = TransferState.Queued;
            _channel.Writer.TryWrite(item);
        }
    }

    public async Task WhenIdleAsync(CancellationToken ct)
    {
        // After DisposeAsync nothing will ever run again: queued items stay queued, so stop waiting.
        while (!_disposed && (Snapshot().Any(i => i.State is TransferState.Queued or TransferState.Running) || !_running.IsEmpty))
            await Task.Delay(20, ct);
    }

    private volatile bool _disposed;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; // a second dispose (owner toggled push off, then app shutdown) does nothing
        _disposed = true;
        await _shutdown.CancelAsync();
        _channel.Writer.TryComplete();
        foreach (var c in _running.Values) c.Stop(StopReason.Pause);
        try { await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* shutting down */ }
        // Nothing here runs again: Paused / NeedsDecision items left behind must not keep their targets from the next
        // writer (Browse reconnects, Push is rebuilt after a site edit, the AI queue closes).
        foreach (var item in Snapshot()) item.ReleaseDestination();
        _shutdown.Dispose();
    }

    // ---------------------------------------------------------------- worker

    private TransferItem Enqueue(TransferItem item)
    {
        lock (_itemsLock) Items.Add(item);
        _channel.Writer.TryWrite(item);
        return item;
    }

    private TransferItem? Find(Guid id) => Snapshot().FirstOrDefault(i => i.Id == id);

    /// <summary>Thread-safe copy of the items, in enqueue order (UIs poll this instead of binding <see cref="Items"/>).</summary>
    public IReadOnlyList<TransferItem> Snapshot() { lock (_itemsLock) return Items.ToList(); }

    /// <summary>Forgets Completed, Skipped and Cancelled items.</summary>
    public void RemoveFinished()
    {
        lock (_itemsLock)
            foreach (var item in Items.Where(i => i.State is TransferState.Completed or TransferState.Skipped or TransferState.Cancelled).ToList())
                Items.Remove(item);
    }

    private async Task WorkerAsync()
    {
        IRemoteFileSystem? remote = null;
        IItemLease? held = null; // a gate handed on to the next ready item, with its open connection
        async Task LetGoAsync()
        {
            // Close the connection first, then free the gate (same order as RunItemAsync's own release).
            await SafeDisposeAsync(remote);
            remote = null;
            var lease = held;
            held = null;
            if (lease != null) await lease.DisposeAsync();
        }
        try
        {
            await foreach (var first in _channel.Reader.ReadAllAsync(_shutdown.Token))
            {
                for (var item = first; item != null;)
                {
                    // One worker takes the item: pausing a queued item and resuming it leaves the old copy in the
                    // channel, and with two connections or more both copies would start the same file.
                    bool claimed;
                    lock (item)
                    {
                        claimed = item.State == TransferState.Queued && !item.Claimed;
                        if (claimed) item.Claimed = true;
                    }
                    if (!claimed)
                    {
                        if (held != null) await LetGoAsync(); // handed on to an item paused, cancelled or taken meanwhile
                        break;
                    }
                    (remote, held) = await RunItemAsync(item, remote, held);
                    TransferItem? next = null;
                    if (held != null)
                    {
                        next = NextReady();
                        var handedOn = next == null ? null : HandOn(held, next);
                        if (handedOn == null) await LetGoAsync(); // nothing ready, or someone waits: release now
                        else held = handedOn;
                    }
                    else if (_gate != null)
                    {
                        remote = null; // closed by RunItemAsync before the gate was released
                    }
                    ItemSettled?.Invoke(item);
                    _reports.Publish(new TransferReport(item.Direction, item.Name, item.TransferredBytes, item.State), TransferDone);
                    item = next;
                }
            }
        }
        catch (OperationCanceledException) { /* shutdown */ }
        finally
        {
            await LetGoAsync();
        }
    }

    /// <summary>The next item waiting in the channel that is still Queued (stale ones are dropped, as the worker would).</summary>
    private TransferItem? NextReady()
    {
        while (_channel.Reader.TryRead(out var next))
            if (next.State == TransferState.Queued) return next;
        return null;
    }

    private static IItemLease? HandOn(IItemLease held, TransferItem next)
    {
        try { return held.ContinueWith(next); }
        catch (Exception) { return null; } // a broken hand-on just releases as usual
    }

    /// <param name="held">A gate handed on from the previous item (with <paramref name="remote"/> still open), or null.</param>
    /// <returns>The connection, and the gate when the item ended cleanly with it still held and connected (the caller
    /// hands it on or releases it); otherwise the gate was already released.</returns>
    private async Task<(IRemoteFileSystem? Remote, IItemLease? Held)> RunItemAsync(TransferItem item, IRemoteFileSystem? remote,
        IItemLease? held)
    {
        var control = new Control();
        _running[item.Id] = control;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(control.Token, _shutdown.Token);
        var ct = linked.Token;
        IItemLease? lease = held;
        var keep = false;
        try
        {
            if (_locks != null && item.Lock == null)
            {
                // The target first, and never wait for it holding the site: on a PS5 the writer holding the target
                // needs that same one connection to finish (an AI item), so waiting with it would deadlock both.
                var key = _keyOf!(item);
                item.Lock = _locks.TryTake(key, _lockHolder);
                if (item.Lock == null)
                {
                    if (lease != null)
                    {
                        await SafeDisposeAsync(remote); // a handed-on gate comes with its open connection
                        remote = null;
                        var handedOn = lease;
                        lease = null;
                        await handedOn.DisposeAsync();
                    }
                    item.Lock = await _locks.TakeWhenFreeAsync(key, _lockHolder, w => item.WaitingFor = w, ct);
                }
            }
            if (_gate != null && lease == null)
            {
                try { lease = await _gate(item, ct); }
                catch (SiteUnavailableException e)
                {
                    item.Error = e.Message;
                    item.State = TransferState.Paused; // not the file's fault: no attempt spent
                    return (remote, null);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    item.Error = e.Message; // a gate bug must not kill the worker
                    item.Failure = e;
                    item.State = TransferState.Failed;
                    return (remote, null);
                }
            }
            item.State = TransferState.Running;
            item.Error = null;
            item.Failure = null;
            var freeRestarts = 0;
            while (true)
            {
                item.Attempts++;
                try
                {
                    if (remote is not { IsConnected: true })
                    {
                        await SafeDisposeAsync(remote);
                        remote = null;
                        var fresh = _remoteFactory();
                        try { await fresh.ConnectAsync(ct); }
                        catch
                        {
                            // A half-made connection (TCP up, no greeting yet) must not stay open: on a PS5 it would be
                            // served later and hold ftpsrv's only session.
                            await SafeDisposeAsync(fresh);
                            throw;
                        }
                        remote = fresh;
                    }
                    var outcome = item.Direction == TransferDirection.Download
                        ? await DownloadOnceAsync(remote, item, ct)
                        : await UploadOnceAsync(remote, item, ct);
                    item.BytesPerSecond = 0;
                    item.Eta = null;
                    item.State = outcome;
                    keep = lease != null && remote is { IsConnected: true };
                    return (remote, keep ? lease : null);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // An interrupted FTP connection is in an unknown state: start a new one next time.
                    await SafeDisposeAsync(remote);
                    remote = null;
                    if (e is ResumeNotSupportedException && freeRestarts++ < MaxAttempts)
                    {
                        // Resume isn't possible here (a phone folder without "rw", a source that can't seek): start
                        // over from 0 at once. Not a failed attempt; offset 0 can't hit this again, the cap is a guard.
                        item.ForceRestart = true;
                        item.Attempts--;
                        continue;
                    }
                    if (e is ResumeNotSupportedException) item.ForceRestart = true;
                    if (lease != null && !IsPermanent(e) && await lease.UnavailableReasonAsync(ct) is { } gone)
                    {
                        item.Attempts--; // the site went away: not the file's fault
                        item.Error = gone;
                        item.State = TransferState.Paused;
                        return (remote, null);
                    }
                    if (IsPermanent(e) || item.Attempts >= MaxAttempts)
                    {
                        item.Error = e.Message;
                        item.Failure = e;
                        item.State = TransferState.Failed;
                        return (remote, null);
                    }
                    item.Error = $"Retrying ({item.Attempts}/{MaxAttempts - 1}): {e.Message}";
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, item.Attempts - 1)), _time, ct);
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            await SafeDisposeAsync(remote);
            remote = null;
            item.BytesPerSecond = 0;
            item.Eta = null;
            if (control.Reason == StopReason.Cancel)
            {
                item.State = TransferState.Cancelled;
                DeletePart(item);
            }
            else
            {
                item.State = TransferState.Paused; // explicit pause, or app shutting down
            }
            return (remote, null);
        }
        finally
        {
            _running.TryRemove(item.Id, out _);
            lock (item) item.Claimed = false;
            if (lease != null && !keep)
            {
                // Every path (done, failed, paused, cancelled, shutdown) — unless the caller may hand the gate on to the
                // next item: close the connection, then free the gate.
                await SafeDisposeAsync(remote);
                await lease.DisposeAsync();
            }
        }
    }

    /// <summary>Reads the uploaded file back and compares SHA-256 with the local file (slow: reads the whole file).</summary>
    private async Task<bool> SameContentAsync(IRemoteFileSystem remote, TransferItem item, CancellationToken ct)
    {
        using var localHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var remoteHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        await using (var file = _local.OpenRead(item.LocalPath, 0))
            for (int n; (n = await file.ReadAsync(buffer, ct)) > 0;) localHash.AppendData(buffer, 0, n);
        await using (var copy = await remote.OpenReadAsync(item.RemotePath, 0, ct))
            for (int n; (n = await copy.ReadAsync(buffer, ct)) > 0;) remoteHash.AppendData(buffer, 0, n);
        return localHash.GetHashAndReset().AsSpan().SequenceEqual(remoteHash.GetHashAndReset());
    }

    private static bool IsPermanent(Exception e) =>
        e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or ChangedSinceApprovalException
            or Ai.AiRefusedException
            or FingerprintMismatchException or System.Security.Authentication.AuthenticationException
            or Push.LoginRefusedException or Push.TargetFolderProblemException
            // Wrong password / TLS required: retrying only gets the IP blocked by the server.
            or FluentFTP.Exceptions.FtpAuthenticationException or Renci.SshNet.Common.SshAuthenticationException
        || e is FluentFTP.Exceptions.FtpCommandException { CompletionCode: "530" or "534" }
        || (e.InnerException != null && IsPermanent(e.InnerException));

    /// <summary>An approved source must still be what the owner saw (size, and last-write when it was known).</summary>
    private static void CheckApproved(TransferItem item, long size, DateTimeOffset? lastWriteUtc)
    {
        if (item.Approved is not { } a) return;
        if (a.Size != size || (a.LastWriteUtc is { } t && lastWriteUtc != t)) throw new ChangedSinceApprovalException();
    }

    private void MoveLock(TransferItem item)
    {
        if (item.Lock != null && _keyOf != null) item.Lock.Move(_keyOf(item));
    }

    /// <summary>Decision for a target that existed before Ferry touched it. Never resumes.</summary>
    private static ConflictAction DecideExisting(TransferItem item) =>
        item.Conflict is ConflictAction.Overwrite or ConflictAction.Skip or ConflictAction.Rename ? item.Conflict : ConflictAction.Ask;

    private async Task<TransferState> DownloadOnceAsync(IRemoteFileSystem remote, TransferItem item, CancellationToken ct)
    {
        var src = await remote.StatAsync(item.RemotePath, ct) ?? throw new FileNotFoundException("Remote file not found.", item.RemotePath);
        if (src.IsDirectory) throw new FileNotFoundException("Remote path is a folder.", item.RemotePath);
        CheckApproved(item, src.Size, src.Modified);
        item.TotalBytes = src.Size;

        var part = item.LocalPath + PartSuffix;
        if (_local.Stat(part) == null && _local.Stat(item.LocalPath) != null && !item.TargetStarted)
        {
            switch (DecideExisting(item))
            {
                case ConflictAction.Ask: return TransferState.NeedsDecision;
                case ConflictAction.Skip: return TransferState.Skipped;
                case ConflictAction.Rename:
                    var folder = _local.Parent(item.LocalPath)!;
                    var d = ResumePlanner.Plan(src.Size, src.Modified, 0, null, ConflictAction.Rename,
                        n => _local.Stat(_local.Combine(folder, n)) != null, _local.FileName(item.LocalPath));
                    item.LocalPath = _local.Combine(folder, d.NewTargetName!);
                    MoveLock(item);
                    part = item.LocalPath + PartSuffix;
                    break;
                // Overwrite: download into a fresh .ferrypart; the old file is replaced only when complete.
            }
        }

        long offset = 0;
        // ForceRestart: the local folder couldn't resume last time (a phone folder without "rw"): write the part from 0.
        if (!item.ForceRestart && _local.Stat(part) is { } partial)
        {
            // A .ferrypart is always Ferry's own partial download, so it may be resumed.
            var d = ResumePlanner.Plan(src.Size, src.Modified, partial.Size, null, ConflictAction.Resume, _ => false, "");
            if (d.Skip) { _local.Move(part, item.LocalPath, overwrite: true); return TransferState.Completed; }
            offset = d.StartOffset;
        }

        if (_local.Parent(part) is { } dir) _local.CreateFolder(dir);
        await using (var file = _local.OpenWriteAt(part, offset))
        {
            item.TargetStarted = true;
            item.ForceRestart = false;
            await using var stream = await remote.OpenReadAsync(item.RemotePath, offset, ct);
            await CopyAsync(stream, file, item, offset, ct);
        }

        var got = _local.Stat(part)?.Size ?? -1;
        if (got != src.Size) throw new IOException($"Size mismatch after download: got {got}, expected {src.Size}.");
        _local.Move(part, item.LocalPath, overwrite: true);
        return TransferState.Completed;
    }

    private async Task<TransferState> UploadOnceAsync(IRemoteFileSystem remote, TransferItem item, CancellationToken ct)
    {
        var local = _local.Stat(item.LocalPath);
        if (local is not { IsFolder: false }) throw new FileNotFoundException("Local file not found.", item.LocalPath);
        CheckApproved(item, local.Size, local.ModifiedUtc is { } m ? new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Utc)) : null);
        item.TotalBytes = local.Size;

        long offset = 0;
        var dst = await remote.StatAsync(item.RemotePath, ct);
        if (dst is { IsDirectory: true }) throw new IOException($"{item.RemotePath} is a folder on the server.");
        if (dst != null && !item.TargetStarted)
        {
            if (item.SameSizeIsDone && dst.Size == local.Size)
            {
                item.AlreadyThere = true;
                return TransferState.Skipped;
            }
            switch (DecideExisting(item))
            {
                case ConflictAction.Ask: return TransferState.NeedsDecision;
                case ConflictAction.Skip: return TransferState.Skipped;
                case ConflictAction.Rename:
                    var parent = RemoteParent(item.RemotePath);
                    var names = (await remote.ListAsync(parent, ct)).Select(e => e.Name).ToHashSet();
                    var d = ResumePlanner.Plan(local.Size, null, dst.Size, null, ConflictAction.Rename, names.Contains, RemoteName(item.RemotePath));
                    item.RemotePath = RemoteCombine(parent, d.NewTargetName!);
                    MoveLock(item);
                    break;
                // Overwrite: offset 0 truncates.
            }
        }
        else if (dst != null && !item.ForceRestart)
        {
            // Partial data on the server was written by this item: continue it (or restart if it grew).
            offset = ResumePlanner.Plan(local.Size, null, dst.Size, null, ConflictAction.Resume, _ => false, "") is { Skip: false } d
                ? d.StartOffset
                : local.Size;
        }

        if (offset < local.Size || local.Size == 0) // equal: an earlier attempt already wrote everything
        {
            await using var file = _local.OpenRead(item.LocalPath, offset);
            await using var stream = await remote.OpenWriteAsync(item.RemotePath, offset, ct);
            var first = !item.TargetStarted;
            item.TargetStarted = true;
            if (first) TargetWriteStarted?.Invoke(item);
            item.ForceRestart = false;
            await CopyAsync(file, stream, item, offset, ct);
        }

        var after = await remote.StatAsync(item.RemotePath, ct);
        if (after?.Size != local.Size)
            throw new IOException($"Size mismatch after upload: server has {after?.Size}, expected {local.Size}.");
        if (item.VerifyReadBack && !await SameContentAsync(remote, item, ct))
        {
            item.ForceRestart = true; // the copy is complete but wrong: next attempt writes it again from 0
            throw new IOException("Checksum mismatch after upload.");
        }
        return TransferState.Completed;
    }

    private async Task CopyAsync(Stream from, Stream to, TransferItem item, long startOffset, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        var done = startOffset;
        var samples = new Queue<(long Ticks, long Bytes)>();
        var lastReport = _time.GetTimestamp();
        samples.Enqueue((lastReport, done));
        item.TransferredBytes = done;
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            var now = _time.GetTimestamp();
            // The first block is reported at once (a transfer that stalls right after it still shows its bytes), then
            // at most every ProgressInterval.
            if (done - n != startOffset && _time.GetElapsedTime(lastReport, now) < ProgressInterval) continue;
            lastReport = now;
            samples.Enqueue((now, done));
            while (samples.Count > 2 && _time.GetElapsedTime(samples.Peek().Ticks, now) > SpeedWindow) samples.Dequeue();
            var (t0, b0) = samples.Peek();
            var seconds = _time.GetElapsedTime(t0, now).TotalSeconds;
            item.TransferredBytes = done;
            if (seconds > 0)
            {
                item.BytesPerSecond = (done - b0) / seconds;
                item.Eta = item.BytesPerSecond > 0 ? TimeSpan.FromSeconds((item.TotalBytes - done) / item.BytesPerSecond) : null;
            }
        }
        await to.FlushAsync(ct);
        item.TransferredBytes = done;
    }

    private void DeletePart(TransferItem item)
    {
        if (item.Direction != TransferDirection.Download) return;
        try { _local.DeleteFile(item.LocalPath + PartSuffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task SafeDisposeAsync(IRemoteFileSystem? remote)
    {
        if (remote == null) return;
        try { await remote.DisposeAsync(); } catch { /* connection already broken */ }
    }

    internal static string RemoteCombine(string dir, string relative)
    {
        var rel = relative.Replace('\\', '/').Trim('/');
        return dir.TrimEnd('/') + "/" + rel;
    }

    private static string RemoteParent(string path)
    {
        var i = path.TrimEnd('/').LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    private static string RemoteName(string path) => path.TrimEnd('/')[(path.TrimEnd('/').LastIndexOf('/') + 1)..];
}
