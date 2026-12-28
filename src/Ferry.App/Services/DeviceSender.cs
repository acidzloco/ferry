using System.Net.Sockets;
using Ferry.App.ViewModels;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Transfer;

namespace Ferry.App.Services;

/// <summary>What became of a drop. <paramref name="Message"/> says why it did not work, or null.</summary>
public sealed record SendResult(bool Ok, string? Message, int Files);

/// <summary>
/// Sends dropped or shared files to a device without touching Browse: each device gets its own connection and queue.
/// Files land in the site's <see cref="Site.DropFolder"/>; a PS5 with Push on gets them through its staging folder,
/// one without through its one-connection lease. Received files are only stored: nothing here opens or runs them.
/// Call from the UI thread (it may ask about certificates and existing files).
/// </summary>
public sealed class DeviceSender : IAsyncDisposable
{
    /// <summary>A device's connection as it was set up; an edited site gets a new one and this one finishes its work.</summary>
    private sealed record Line(Site Site, ConnectionProfile Setup, ConnectionViewModel Connection);

    private readonly SiteStore _sites;
    private readonly Func<ConnectionViewModel> _newConnection;
    private readonly PushHub? _push;
    private readonly IDialogService _dialogs;
    private readonly IFileSystem _local;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, SemaphoreSlim> _gates = [];
    private readonly List<Line> _lines = [];
    private readonly CancellationTokenSource _life = new();

    public DeviceSender(SiteStore sites, Func<ConnectionViewModel> newConnection, PushHub? push, IDialogService dialogs, IFileSystem? local = null)
    {
        _sites = sites;
        _newConnection = newConnection;
        _push = push;
        _dialogs = dialogs;
        _local = local ?? LocalDiskFileSystem.Instance;
        sites.Changed += OnSitesChanged;
    }

    /// <summary>The queues with files sent this way (any thread).</summary>
    public IReadOnlyList<(Site Site, TransferQueue Queue)> Queues
    {
        get { lock (_lock) return [.. _lines.Where(l => l.Connection.Queue != null).Select(l => (l.Site, l.Connection.Queue!))]; }
    }

    public async Task<SendResult> SendAsync(Guid id, IReadOnlyList<string> paths, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        ct = linked.Token;
        SemaphoreSlim gate;
        lock (_lock) gate = _gates.TryGetValue(id, out var g) ? g : _gates[id] = new SemaphoreSlim(1, 1);
        try
        {
            await gate.WaitAsync(ct); // a second drop waits for the first one's connection and uses it
            try
            {
                if (Find(id) is not { } site) return Gone;
                if (paths.Count == 0) return new(true, null, 0);
                return site is { Kind: SiteKind.PS5, PushEnabled: true, StagingFolder: { Length: > 0 } staging }
                    ? await StageAsync(site, staging, paths, ct)
                    : await QueueAsync(site, paths, ct);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return new(false, "Cancelled", 0);
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e))
        {
            return new(false, RemoteErrors.Describe(e), 0);
        }
    }

    private static readonly SendResult Gone = new(false, "This device is no longer saved.", 0);

    private Site? Find(Guid id) => _sites.Sites.FirstOrDefault(s => s.Id == id);

    // ---- over the network ----

    private async Task<SendResult> QueueAsync(Site site, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var line = await LineAsync(site, ct);
        if (line.Connection is not { IsConnected: true, Queue: { } queue } connection)
        {
            await DropAsync(line);
            if (Find(site.Id) == null) return Gone;
            return new(false, IsUnreachable(line.Connection.Failure) ? Unreachable(site) : line.Connection.Error ?? Unreachable(site), 0);
        }
        if (Find(site.Id) == null) // deleted while it connected
        {
            await DropAsync(line);
            return Gone;
        }

        var folder = site.Kind == SiteKind.PS5 ? site.PushTarget : site.DropFolder;
        var target = folder.TrimEnd('/');
        var before = queue.Snapshot().Select(i => i.Id).ToHashSet();
        var refused = false;
        string? problem = null;
        try
        {
            // The walk opens its own connection (or the PS5's one), so it also shows whether the device is still there.
            await connection.WalkAsync(async remote =>
            {
                if (target.Length > 0)
                {
                    try
                    {
                        await remote.CreateDirectoryAsync(target, ct);
                        refused = !await IsFolderAsync(remote, target, ct); // FTP: a refused MKD is not an exception
                    }
                    catch (Exception e) when (RemoteErrors.IsExpected(e) && !IsUnreachable(e))
                    {
                        refused = true;
                    }
                    if (refused) return;
                }
                foreach (var path in paths)
                {
                    var name = _local.FileName(path);
                    if (name.Length == 0 || _local.Stat(path) is not { } entry)
                    {
                        problem = $"Could not read {path}";
                        continue;
                    }
                    if (entry.IsFolder) await queue.EnqueueFolderUploadAsync(path, $"{target}/{name}", remote, ct);
                    else queue.EnqueueUpload(path, $"{target}/{name}");
                }
            });
        }
        catch (Exception e) when (RemoteErrors.IsExpected(e))
        {
            problem = IsUnreachable(e) ? Unreachable(site) : RemoteErrors.Describe(e);
        }
        if (refused)
            problem = $"{site.Name} would not let Ferry make {folder}. Change \"{(site.Kind == SiteKind.PS5 ? "Push to" : "Dropped files go to")}\" in the site's settings.";
        // Transfers use connections of their own: don't hold an idle one on the device.
        await connection.ReleaseBrowserAsync();
        return new(problem == null, problem, queue.Snapshot().Count(i => !before.Contains(i.Id)));
    }

    /// <summary>Any letter case: a Windows device may already have "ferry".</summary>
    private static async Task<bool> IsFolderAsync(IRemoteFileSystem remote, string path, CancellationToken ct)
    {
        if (await remote.StatAsync(path, ct) is { } entry) return entry.IsDirectory;
        var cut = path.LastIndexOf('/');
        var siblings = await remote.ListAsync(cut <= 0 ? "/" : path[..cut], ct);
        return siblings.Any(e => e.IsDirectory && string.Equals(e.Name, path[(cut + 1)..], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The device's connection, opened now if there is none for these settings.</summary>
    private async Task<Line> LineAsync(Site site, CancellationToken ct)
    {
        // The pin may have been saved by the first connect; it is not a different device for that.
        var setup = _sites.Resolve(site) with { PinnedFingerprint = null };
        Line? old;
        lock (_lock) old = _lines.LastOrDefault(l => l.Site.Id == site.Id);
        if (old != null && old.Setup == setup && old.Connection.IsConnected) return old;

        var line = new Line(site, setup, _newConnection());
        await line.Connection.ConnectAsync(_sites.Resolve(site), site.Id, ct);
        lock (_lock) _lines.Add(line);
        if (old != null) _ = DropWhenIdleAsync(old);
        return line;
    }

    private async Task DropWhenIdleAsync(Line line)
    {
        try { if (line.Connection.Queue is { } q) await q.WhenIdleAsync(_life.Token); }
        catch (OperationCanceledException) { return; } // closing: DisposeAsync has it
        await DropAsync(line);
    }

    private async Task DropAsync(Line line)
    {
        lock (_lock) _lines.Remove(line);
        try { await line.Connection.DisposeAsync(); }
        catch (Exception) { /* already gone */ }
    }

    private void OnSitesChanged()
    {
        var saved = _sites.Sites.Select(s => s.Id).ToHashSet();
        List<Line> gone;
        lock (_lock) gone = [.. _lines.Where(l => !saved.Contains(l.Site.Id))];
        foreach (var line in gone) _ = DropAsync(line); // a deleted device takes its queue with it
    }

    private static string Unreachable(Site site) => site.Kind == SiteKind.Phone
        ? $"{site.Name} is not receiving files. On the phone: Settings → Share from this phone → Start."
        : $"{site.Name} is not answering. Start its Ferry server and try again.";

    /// <summary>Nobody answered (as opposed to: it answered and said no).</summary>
    private static bool IsUnreachable(Exception? e)
    {
        for (; e != null; e = e.InnerException)
            if (e is SocketException or TimeoutException) return true;
        return false;
    }

    // ---- PS5 with Push: into the staging folder ----

    private async Task<SendResult> StageAsync(Site site, string staging, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var files = new List<(string From, string To)>();
        string? problem = null;
        await Task.Run(() =>
        {
            _local.CreateFolder(staging);
            foreach (var path in paths)
            {
                var name = _local.FileName(path);
                if (name.Length == 0 || _local.Stat(path) is not { } entry) { problem = $"Could not read {path}"; continue; }
                List(entry, _local.Combine(staging, name)); // listed first: a folder dropped into itself ends
            }
        }, ct);
        void List(FsEntry entry, string to)
        {
            ct.ThrowIfCancellationRequested();
            if (!entry.IsFolder) { files.Add((entry.Path, to)); return; }
            var children = _local.List(entry.Path);
            _local.CreateFolder(to);
            foreach (var child in children.Where(c => c is { IsProtected: false, IsLink: false })) List(child, _local.Combine(to, child.Name));
        }

        var copied = 0;
        ConflictAction? forAll = null;
        foreach (var (from, wanted) in files)
        {
            var to = wanted;
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) continue; // it is that file
            if (_local.Stat(to) != null)
            {
                var action = forAll;
                if (action == null)
                {
                    if (await _dialogs.AskConflictAsync(_local.FileName(to), "upload") is not { } answer) continue; // closed: leave it
                    action = answer.Action;
                    if (answer.ForAll) forAll = action;
                }
                if (action == ConflictAction.Skip) continue;
                if (action == ConflictAction.Rename) to = FreeName(to);
            }
            await Task.Run(() => CopyAsync(from, to, ct), ct);
            copied++;
        }
        _push?.For(site.Id)?.RescanNow();
        return new(problem == null, problem, copied);
    }

    /// <summary>Copies under a name Push ignores, then renames: Push never sees half a file.</summary>
    private async Task CopyAsync(string from, string to, CancellationToken ct)
    {
        var part = to + TransferQueue.PartSuffix;
        try
        {
            await using (var source = _local.OpenRead(from))
            await using (var target = _local.OpenWrite(part, FsWriteMode.Truncate))
                await source.CopyToAsync(target, 1 << 20, ct);
            _local.Move(part, to, overwrite: true); // the owner said overwrite, or it was free
        }
        catch
        {
            try { _local.DeleteFile(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private string FreeName(string path)
    {
        var folder = _local.Parent(path)!;
        var name = _local.FileName(path);
        for (var n = 1; ; n++)
        {
            var candidate = _local.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            if (_local.Stat(candidate) == null) return candidate;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _sites.Changed -= OnSitesChanged;
        await _life.CancelAsync();
        List<Line> all;
        lock (_lock) all = [.. _lines];
        await Task.WhenAll(all.Select(DropAsync)); // each pauses its files
    }
}
