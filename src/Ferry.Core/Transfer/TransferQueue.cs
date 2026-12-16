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

    public TransferQueue(Func<IRemoteFileSystem> remoteFactory, int parallelism,
        ConflictAction defaultConflict = ConflictAction.Ask, TimeProvider? time = null)
    {
        if (parallelism < 1) throw new ArgumentOutOfRangeException(nameof(parallelism));
        _remoteFactory = remoteFactory;
        _defaultConflict = defaultConflict;
        _time = time ?? TimeProvider.System;
        _workers = Enumerable.Range(0, parallelism).Select(_ => Task.Run(WorkerAsync)).ToArray();
    }

    public ObservableCollection<TransferItem> Items { get; } = [];

    public TransferItem EnqueueUpload(string localPath, string remotePath) =>
        Enqueue(new TransferItem(TransferDirection.Upload, localPath, remotePath, _defaultConflict));

    public TransferItem EnqueueDownload(string remotePath, string localPath) =>
        Enqueue(new TransferItem(TransferDirection.Download, localPath, remotePath, _defaultConflict));

    public async Task EnqueueFolderUploadAsync(string localDir, string remoteDir, CancellationToken ct)
    {
        await using var remote = _remoteFactory();
        await remote.ConnectAsync(ct);
        var root = Path.GetFullPath(localDir);
        await remote.CreateDirectoryAsync(remoteDir, ct);
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            await remote.CreateDirectoryAsync(RemoteCombine(remoteDir, Path.GetRelativePath(root, dir)), ct);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            EnqueueUpload(file, RemoteCombine(remoteDir, Path.GetRelativePath(root, file)));
    }

    public async Task EnqueueFolderDownloadAsync(string remoteDir, string localDir, CancellationToken ct)
    {
        await using var remote = _remoteFactory();
        await remote.ConnectAsync(ct);
        var pending = new Stack<(string Remote, string Local)>();
        pending.Push((remoteDir, localDir));
        while (pending.Count > 0)
        {
            var (r, l) = pending.Pop();
            Directory.CreateDirectory(l);
            foreach (var e in await remote.ListAsync(r, ct))
            {
                if (e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue; // cannot exist on this disk
                var local = Path.Combine(l, e.Name);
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
        else if (item.State is TransferState.Queued or TransferState.Paused or TransferState.Failed)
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
        while (Snapshot().Any(i => i.State is TransferState.Queued or TransferState.Running) || !_running.IsEmpty)
            await Task.Delay(20, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        _channel.Writer.TryComplete();
        foreach (var c in _running.Values) c.Stop(StopReason.Pause);
        try { await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* shutting down */ }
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
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(_shutdown.Token))
            {
                if (item.State != TransferState.Queued) continue;
                remote = await RunItemAsync(item, remote);
            }
        }
        catch (OperationCanceledException) { /* shutdown */ }
        finally
        {
            await SafeDisposeAsync(remote);
        }
    }

    private async Task<IRemoteFileSystem?> RunItemAsync(TransferItem item, IRemoteFileSystem? remote)
    {
        var control = new Control();
        _running[item.Id] = control;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(control.Token, _shutdown.Token);
        var ct = linked.Token;
        item.State = TransferState.Running;
        item.Error = null;
        try
        {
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
                        await fresh.ConnectAsync(ct);
                        remote = fresh;
                    }
                    var outcome = item.Direction == TransferDirection.Download
                        ? await DownloadOnceAsync(remote, item, ct)
                        : await UploadOnceAsync(remote, item, ct);
                    item.BytesPerSecond = 0;
                    item.Eta = null;
                    item.State = outcome;
                    return remote;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // An interrupted FTP connection is in an unknown state: start a new one next time.
                    await SafeDisposeAsync(remote);
                    remote = null;
                    if (e is ResumeNotSupportedException) item.ForceRestart = true;
                    if (IsPermanent(e) || item.Attempts >= MaxAttempts)
                    {
                        item.Error = e.Message;
                        item.State = TransferState.Failed;
                        return remote;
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
            return remote;
        }
        finally
        {
            _running.TryRemove(item.Id, out _);
        }
    }

    private static bool IsPermanent(Exception e) =>
        e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException
            or FingerprintMismatchException or System.Security.Authentication.AuthenticationException
            // Wrong password / TLS required: retrying only gets the IP blocked by the server.
            or FluentFTP.Exceptions.FtpAuthenticationException or Renci.SshNet.Common.SshAuthenticationException
        || e is FluentFTP.Exceptions.FtpCommandException { CompletionCode: "530" or "534" }
        || (e.InnerException != null && IsPermanent(e.InnerException));

    /// <summary>Decision for a target that existed before Ferry touched it. Never resumes.</summary>
    private static ConflictAction DecideExisting(TransferItem item) =>
        item.Conflict is ConflictAction.Overwrite or ConflictAction.Skip or ConflictAction.Rename ? item.Conflict : ConflictAction.Ask;

    private async Task<TransferState> DownloadOnceAsync(IRemoteFileSystem remote, TransferItem item, CancellationToken ct)
    {
        var src = await remote.StatAsync(item.RemotePath, ct) ?? throw new FileNotFoundException("Remote file not found.", item.RemotePath);
        if (src.IsDirectory) throw new FileNotFoundException("Remote path is a folder.", item.RemotePath);
        item.TotalBytes = src.Size;

        var part = item.LocalPath + PartSuffix;
        if (!File.Exists(part) && File.Exists(item.LocalPath) && !item.TargetStarted)
        {
            switch (DecideExisting(item))
            {
                case ConflictAction.Ask: return TransferState.NeedsDecision;
                case ConflictAction.Skip: return TransferState.Skipped;
                case ConflictAction.Rename:
                    var folder = Path.GetDirectoryName(Path.GetFullPath(item.LocalPath))!;
                    var d = ResumePlanner.Plan(src.Size, src.Modified, 0, null, ConflictAction.Rename,
                        n => File.Exists(Path.Combine(folder, n)), Path.GetFileName(item.LocalPath));
                    item.LocalPath = Path.Combine(folder, d.NewTargetName!);
                    part = item.LocalPath + PartSuffix;
                    break;
                // Overwrite: download into a fresh .ferrypart; the old file is replaced only when complete.
            }
        }

        long offset = 0;
        if (File.Exists(part))
        {
            // A .ferrypart is always Ferry's own partial download, so it may be resumed.
            var d = ResumePlanner.Plan(src.Size, src.Modified, new FileInfo(part).Length, null, ConflictAction.Resume, _ => false, "");
            if (d.Skip) { File.Move(part, item.LocalPath, overwrite: true); return TransferState.Completed; }
            offset = d.StartOffset;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(part))!);
        await using (var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true))
        {
            item.TargetStarted = true;
            file.SetLength(offset);
            file.Seek(offset, SeekOrigin.Begin);
            await using var stream = await remote.OpenReadAsync(item.RemotePath, offset, ct);
            await CopyAsync(stream, file, item, offset, ct);
        }

        var got = new FileInfo(part).Length;
        if (got != src.Size) throw new IOException($"Size mismatch after download: got {got}, expected {src.Size}.");
        File.Move(part, item.LocalPath, overwrite: true);
        return TransferState.Completed;
    }

    private async Task<TransferState> UploadOnceAsync(IRemoteFileSystem remote, TransferItem item, CancellationToken ct)
    {
        var local = new FileInfo(item.LocalPath);
        if (!local.Exists) throw new FileNotFoundException("Local file not found.", item.LocalPath);
        item.TotalBytes = local.Length;

        long offset = 0;
        var dst = await remote.StatAsync(item.RemotePath, ct);
        if (dst is { IsDirectory: true }) throw new IOException($"{item.RemotePath} is a folder on the server.");
        if (dst != null && !item.TargetStarted)
        {
            switch (DecideExisting(item))
            {
                case ConflictAction.Ask: return TransferState.NeedsDecision;
                case ConflictAction.Skip: return TransferState.Skipped;
                case ConflictAction.Rename:
                    var parent = RemoteParent(item.RemotePath);
                    var names = (await remote.ListAsync(parent, ct)).Select(e => e.Name).ToHashSet();
                    var d = ResumePlanner.Plan(local.Length, null, dst.Size, null, ConflictAction.Rename, names.Contains, RemoteName(item.RemotePath));
                    item.RemotePath = RemoteCombine(parent, d.NewTargetName!);
                    break;
                // Overwrite: offset 0 truncates.
            }
        }
        else if (dst != null && !item.ForceRestart)
        {
            // Partial data on the server was written by this item: continue it (or restart if it grew).
            offset = ResumePlanner.Plan(local.Length, null, dst.Size, null, ConflictAction.Resume, _ => false, "") is { Skip: false } d
                ? d.StartOffset
                : local.Length;
        }

        if (offset < local.Length || local.Length == 0) // equal: an earlier attempt already wrote everything
        {
            await using var file = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            file.Seek(offset, SeekOrigin.Begin);
            await using var stream = await remote.OpenWriteAsync(item.RemotePath, offset, ct);
            item.TargetStarted = true;
            item.ForceRestart = false;
            await CopyAsync(file, stream, item, offset, ct);
        }

        var after = await remote.StatAsync(item.RemotePath, ct);
        if (after?.Size != local.Length)
            throw new IOException($"Size mismatch after upload: server has {after?.Size}, expected {local.Length}.");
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
            if (_time.GetElapsedTime(lastReport, now) < ProgressInterval) continue;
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

    private static void DeletePart(TransferItem item)
    {
        if (item.Direction != TransferDirection.Download) return;
        try { File.Delete(item.LocalPath + PartSuffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
