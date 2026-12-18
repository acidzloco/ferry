using System.Net;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.Core.Ai;

/// <summary>
/// The write tools. Each one, in this order: reach and path rules → read-only → list/stat the target → take every
/// destination lock (any busy → "busy", nothing kept) → one open popup per client → the owner's popup → on Allow,
/// exactly what was shown is done or queued. Deny, timeout, a dropped session and every refusal leave everything as
/// it was, release the locks and write one audit line.
/// </summary>
public sealed partial class AiHelpers
{
    private readonly AiIdempotency _idem = new(time);

    /// <summary>What "Cancel AI transfer" does for a call's locks: closes the popup before Allow, cancels its items after.</summary>
    private sealed class CancelBox
    {
        public volatile Action Act = () => { };
    }

    private sealed record Prepared(AiWriteRequest Request, Func<CancellationToken, Task<AiWriteResult>> Run);

    private sealed record Call(AiCaller Caller, List<DestinationLock> Taken, DestinationHolder Holder, CancelBox Box);

    public Task<AiWriteResult> QueueUploadAsync(AiCaller c, string fromLocation, string fromPath, string toLocation, string toPath,
        string? requestId, CancellationToken ct) =>
        WriteAsync(c, "queue_upload", $"{fromLocation} {fromPath} -> {toLocation} {toPath}", requestId, ct,
            call => PrepareUploadAsync(call, fromLocation, fromPath, toLocation, toPath, ct));

    public Task<AiWriteResult> QueueDownloadAsync(AiCaller c, string fromLocation, string fromPath, string toLocation, string toPath,
        string? requestId, CancellationToken ct) =>
        WriteAsync(c, "queue_download", $"{fromLocation} {fromPath} -> {toLocation} {toPath}", requestId, ct,
            call => PrepareDownloadAsync(call, fromLocation, fromPath, toLocation, toPath, ct));

    public Task<AiWriteResult> MkdirAsync(AiCaller c, string location, string path, string? requestId, CancellationToken ct) =>
        WriteAsync(c, "mkdir", $"{location} {path}", requestId, ct, call => PrepareMkdirAsync(call, location, path, ct));

    public Task<AiWriteResult> RenameAsync(AiCaller c, string location, string fromPath, string toPath, string? requestId, CancellationToken ct) =>
        WriteAsync(c, "rename", $"{location} {fromPath} -> {toPath}", requestId, ct, call => PrepareRenameAsync(call, location, fromPath, toPath, ct));

    public Task<AiWriteResult> DeleteAsync(AiCaller c, string location, string path, string? requestId, CancellationToken ct) =>
        WriteAsync(c, "delete", $"{location} {path}", requestId, ct, call => PrepareDeleteAsync(call, location, path, ct));

    private async Task<AiWriteResult> WriteAsync(AiCaller c, string tool, string where, string? requestId, CancellationToken ct,
        Func<Call, Task<Prepared>> prepare)
    {
        var repeat = false;
        try
        {
            var result = await _idem.RunAsync(c.Identity.Key, requestId, () => DecideAsync(c, tool, where, ct, prepare), () => repeat = true);
            if (repeat) audit.Call(c.Identity, tool, where, "repeat", result.Outcome);
            return result;
        }
        catch (Exception e) when (repeat)
        {
            audit.Call(c.Identity, tool, where, "repeat", e.Message);
            throw;
        }
    }

    private async Task<AiWriteResult> DecideAsync(AiCaller c, string tool, string where, CancellationToken ct, Func<Call, Task<Prepared>> prepare)
    {
        using var popupCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var box = new CancelBox();
        box.Act = () => { try { popupCts.Cancel(); } catch (ObjectDisposedException) { } };
        var call = new Call(c, [], new DestinationHolder(c.Identity.Label, () => box.Act()), box);
        try
        {
            var p = await prepare(call);
            if (Interlocked.Increment(ref c.OpenPopups) > 1)
            {
                Interlocked.Decrement(ref c.OpenPopups);
                throw new AiRefusedException(AiText.OneAtATime);
            }
            AiDecision decision;
            try { decision = await approver.ApproveWriteAsync(p.Request, popupCts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { decision = AiDecision.Deny; } // "Cancel AI transfer"
            finally { Interlocked.Decrement(ref c.OpenPopups); }
            switch (decision)
            {
                case AiDecision.TimedOut: throw new AiRefusedException(AiText.Timeout);
                case AiDecision.Deny: throw new AiRefusedException(AiText.Denied);
                case AiDecision.DenyAndDisconnect: throw new AiRefusedException(AiText.Denied, disconnect: true);
            }
            box.Act = () => { };
            AiWriteResult result;
            try { result = await p.Run(ct); }
            catch (Exception e) when (e is not (AiRefusedException or OperationCanceledException))
            {
                throw e is UnauthorizedAccessException u ? Refusal(u) : new IOException(AiText.Failed(tool));
            }
            audit.Call(c.Identity, tool, where, "allowed", result.Outcome == "queued" ? $"queued {result.TransferIds.Count}" : result.Outcome);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            audit.Call(c.Identity, tool, where, "cancelled");
            throw;
        }
        catch (Exception e) when (e is AiRefusedException or IOException)
        {
            audit.Call(c.Identity, tool, where, e.Message switch
            {
                AiText.Denied => "denied",
                AiText.Timeout => "timeout",
                _ => e.Message,
            });
            throw;
        }
        finally
        {
            foreach (var l in call.Taken) l.Dispose(); // empty once queued items own their locks
        }
    }

    // ---- shared steps ----

    private void Take(Call call, DestinationKey key, string display, bool folder = false)
    {
        if (folder && locks.HeldUnder(key)) throw new AiRefusedException(AiText.Busy(SafeText.Escape(display)));
        var l = locks.TryTake(key, call.Holder) ?? throw new AiRefusedException(AiText.Busy(SafeText.Escape(display)));
        call.Taken.Add(l);
    }

    private static string Rel(IEnumerable<string> segments) => "/" + string.Join('/', segments);

    private static string Shown(string location, IEnumerable<string> segments) => SafeText.Escape($"{location} {Rel(segments)}");

    private static AiRefusedException Outside() => new(AiText.OutsideReach);

    private (AiLocation Loc, IReadOnlyList<string> Segments) Resolve(string location, string path)
    {
        var loc = reach.Resolve(location);
        return (loc, AiPaths.Segments(path, local: loc is AiLocalLocation));
    }

    /// <summary>A site call before the popup: refusals pass through, anything else is "couldn't reach".</summary>
    private async Task<T> OnSiteAsync<T>(AiSiteLocation site, string location, AiCaller c, Func<IRemoteFileSystem, Task<T>> work, CancellationToken ct)
    {
        try { return await conns.UseAsync(site.Site, work, ct, c.Identity.Label); }
        catch (Exception e) when (e is not (AiRefusedException or OperationCanceledException or NotFoundException)) { throw new IOException(AiText.Unreachable(location)); }
    }

    /// <summary>The thing named isn't there (Ferry's own text, safe to pass on).</summary>
    private sealed class NotFoundException(string message) : IOException(message);

    private static DateTimeOffset? Utc(DateTime? t) => t is { } m ? new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Utc)) : null;

    private void Logged(AiCaller c, string verb, AiLocalLocation loc, IEnumerable<string> segments, IEnumerable<string>? to = null) =>
        writeLog?.Record("AI:" + c.Identity.Label, IPAddress.Loopback, verb, "/" + loc.Folder.Name + Rel(segments),
            to == null ? null : "/" + loc.Folder.Name + Rel(to));

    private static string[] Split(string relative) => relative.Split('/');

    private static bool IsSameOrInside(string path, string folder)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string p, f;
        try { p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        return string.Equals(p, f, cmp) || p.StartsWith(f + Path.DirectorySeparatorChar, cmp);
    }

    // ---- queue_upload: local:<folder> → site:<site> (into the folder `to`, keeping the name) ----

    private async Task<Prepared> PrepareUploadAsync(Call call, string fromLocation, string fromPath, string toLocation, string toPath, CancellationToken ct)
    {
        var (fromLoc, fromSegs) = Resolve(fromLocation, fromPath);
        var (toLoc, toSegs) = Resolve(toLocation, toPath);
        if (fromLoc is not AiLocalLocation from || toLoc is not AiSiteLocation to) throw Outside();
        var name = fromSegs.Count > 0 ? fromSegs[^1] : from.Folder.Name;
        if (AiPaths.Segments(name, local: false).Count != 1) throw Outside();
        var src = Jailed(() => jail.ToPhysical(from.Folder, fromSegs));
        var st = Jailed(() => jail.Stat(src)) ?? throw new IOException(AiText.NotFound(fromLocation, fromPath));
        var targetSegs = toSegs.Append(name).ToArray();
        var target = AiPaths.RemoteJoin(to.RemoteRoot, targetSegs);

        var files = new List<(string Local, string[] Rel, long Size, DateTimeOffset? Time)>();
        var leftOut = 0;
        if (!st.IsFolder) files.Add((src, [], st.Size, Utc(st.ModifiedUtc)));
        else
        {
            var tree = Jailed(() => AiTree.ListLocal(jail, src));
            leftOut = tree.LeftOut;
            files.AddRange(tree.Files.Select(f => (Path.Combine([src, .. Split(f.Relative)]), Split(f.Relative), f.Size, f.LastWriteUtc)));
        }
        string RemoteOf(string[] rel) => AiPaths.RemoteJoin(to.RemoteRoot, [.. targetSegs, .. rel]);

        var already = await OnSiteAsync(to, toLocation, call.Caller, async r =>
        {
            if (!st.IsFolder) return await r.StatAsync(target, ct) != null ? 1 : 0;
            if (await r.StatAsync(target, ct) is not { IsDirectory: true }) return 0;
            var there = (await AiTree.ListRemoteAsync(r, target, int.MaxValue, ct)).Files.Select(f => f.Relative).ToHashSet(StringComparer.Ordinal);
            return files.Count(f => there.Contains(string.Join('/', f.Rel)));
        }, ct);

        foreach (var f in files) Take(call, DestinationKey.Remote(to.Site.Id, RemoteOf(f.Rel)), $"{toLocation} {Rel([.. targetSegs, .. f.Rel])}");
        var locksInOrder = call.Taken.ToList();

        var request = new AiWriteRequest(call.Caller.Identity, "upload", Shown(fromLocation, fromSegs), Shown(toLocation, targetSegs),
            files.Sum(f => f.Size), st.IsFolder ? files.Count : null, leftOut, already, null);
        return new Prepared(request, async runCt =>
        {
            var folders = files.Select(f => f.Rel.Length > 1 ? RemoteOf(f.Rel[..^1]) : st.IsFolder ? target : AiPaths.RemoteJoin(to.RemoteRoot, toSegs))
                .Distinct(StringComparer.Ordinal).Where(d => d != AiPaths.RemoteJoin(to.RemoteRoot, [])).OrderBy(d => d.Length).ToList();
            if (st.IsFolder && !folders.Contains(target)) folders.Insert(0, target);
            if (folders.Count > 0)
                await conns.UseAsync(to.Site, async r => { foreach (var d in folders) await r.CreateDirectoryAsync(d, runCt); return 0; }, runCt, call.Caller.Identity.Label);
            return Enqueue(call, to.Site, locksInOrder, files.Select(f => (TransferDirection.Upload, f.Local, RemoteOf(f.Rel),
                new ApprovedSnapshot(f.Size, f.Time), (Action)(() => { }))).ToList());
        });
    }

    /// <summary>Queues exactly the listed set; each item owns its lock from here on.</summary>
    private AiWriteResult Enqueue(Call call, Site site, List<DestinationLock> itemLocks,
        List<(TransferDirection Dir, string Local, string Remote, ApprovedSnapshot Approved, Action Done)> work)
    {
        if (work.Count == 0) return new AiWriteResult("done", []);
        var q = conns.QueueFor(site);
        var items = new List<TransferItem>();
        for (var i = 0; i < work.Count; i++)
        {
            var (dir, local, remote, approved, done) = work[i];
            var l = itemLocks[i];
            call.Taken.Remove(l);
            Action<TransferItem> configure = it => { it.AskedBy = call.Caller.Identity.Label; it.Approved = approved; it.Lock = l; };
            var item = dir == TransferDirection.Upload ? q.EnqueueUpload(local, remote, configure) : q.EnqueueDownload(remote, local, configure);
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TransferItem.State) && item.State == TransferState.Completed) done(); };
            items.Add(item);
        }
        call.Box.Act = () => { foreach (var it in items) q.Cancel(it.Id); };
        return new AiWriteResult("queued", items.Select(i => i.Id).ToList());
    }

    // ---- queue_download: site:<site> → local:<folder> (into the folder `to`, keeping the name) ----

    private async Task<Prepared> PrepareDownloadAsync(Call call, string fromLocation, string fromPath, string toLocation, string toPath, CancellationToken ct)
    {
        var (fromLoc, fromSegs) = Resolve(fromLocation, fromPath);
        var (toLoc, toSegs) = Resolve(toLocation, toPath);
        if (fromLoc is not AiSiteLocation from || toLoc is not AiLocalLocation to) throw Outside();
        if (to.ReadOnly) throw new AiRefusedException(AiText.ReadOnly);
        var name = fromSegs.Count > 0 ? fromSegs[^1] : from.RemoteRoot.TrimEnd('/').Split('/')[^1] is { Length: > 0 } last ? last : from.Site.Name;
        try { if (AiPaths.Segments(name, local: true).Count != 1) throw Outside(); }
        catch (AiRefusedException) { throw Outside(); }
        var destFolder = Jailed(() => jail.ToPhysical(to.Folder, toSegs));
        var src = AiPaths.RemoteJoin(from.RemoteRoot, fromSegs);
        var targetSegs = toSegs.Append(name).ToArray();

        var (isFolder, listed, remoteLeftOut) = await OnSiteAsync(from, fromLocation, call.Caller, async r =>
        {
            var st = await r.StatAsync(src, ct) ?? throw new NotFoundException(AiText.NotFound(fromLocation, fromPath));
            if (!st.IsDirectory) return (false, new List<AiTreeFile> { new("", st.Size, st.Modified) }, 0);
            var tree = await AiTree.ListRemoteAsync(r, src, AiTree.DefaultCap, ct);
            return (true, tree.Files.ToList(), tree.LeftOut);
        }, ct);

        var files = new List<(string Local, string Remote, string[] Rel, AiTreeFile File)>();
        var leftOut = remoteLeftOut;
        var already = 0;
        foreach (var f in listed)
        {
            var rel = f.Relative.Length == 0 ? [] : Split(f.Relative);
            string local;
            try
            {
                if (rel.Length > 0 && AiPaths.Segments(f.Relative, local: true).Count != rel.Length) { leftOut++; continue; }
                local = Path.Combine([destFolder, name, .. rel]);
                jail.CheckWrite(local);
                if (jail.Stat(local) != null) already++;
            }
            catch (Exception e) when (e is AiRefusedException or UnauthorizedAccessException) { leftOut++; continue; }
            files.Add((local, AiPaths.RemoteJoin(src, rel), rel, f));
        }
        foreach (var f in files) Take(call, DestinationKey.Local(f.Local), $"{toLocation} {Rel([.. targetSegs, .. f.Rel])}");
        var locksInOrder = call.Taken.ToList();

        // Files land in destFolder\name\…: warn when that is a staging folder, inside one, or around one.
        // Compared as the real paths (a staging folder may be named through a junction or short name).
        var landing = Server.ShareRoot.RealPath(Path.Combine(destFolder, name));
        var staging = pushSites().FirstOrDefault(s => s.Kind == SiteKind.PS5 && s.StagingFolder is { Length: > 0 } sf
            && Server.ShareRoot.RealPath(sf) is var real && (IsSameOrInside(landing, real) || IsSameOrInside(real, landing)));
        var request = new AiWriteRequest(call.Caller.Identity, "download", Shown(fromLocation, fromSegs), Shown(toLocation, targetSegs),
            files.Sum(f => f.File.Size), isFolder ? files.Count : null, leftOut, already,
            staging == null ? null : SafeText.Escape($"this is the staging folder of PS5 '{staging.Name}': files will then be pushed to the PS5"));
        return new Prepared(request, _ => Task.FromResult(Enqueue(call, from.Site, locksInOrder, files.Select(f =>
            (TransferDirection.Download, f.Local, f.Remote, new ApprovedSnapshot(f.File.Size, f.File.LastWriteUtc),
                (Action)(() => Logged(call.Caller, "STOR", to, [.. targetSegs, .. f.Rel])))).ToList())));
    }

    // ---- mkdir (parents too) ----

    private async Task<Prepared> PrepareMkdirAsync(Call call, string location, string path, CancellationToken ct)
    {
        var (loc, segs) = Resolve(location, path);
        if (segs.Count == 0) throw new AiRefusedException(AiText.Exists);
        if (loc.ReadOnly) throw new AiRefusedException(AiText.ReadOnly);
        var request = new AiWriteRequest(call.Caller.Identity, "create folder", Shown(location, segs), null, null, null, 0, 0, null);
        if (loc is AiLocalLocation local)
        {
            var phys = Jailed(() => jail.ToPhysical(local.Folder, segs));
            Jailed(() => { jail.CheckWrite(phys); return 0; });
            if (jail.Stat(phys) != null) throw new AiRefusedException(AiText.Exists);
            Take(call, DestinationKey.Local(phys), $"{location} {Rel(segs)}");
            return new Prepared(request, _ =>
            {
                jail.CreateFolder(phys);
                Logged(call.Caller, "MKD", local, segs);
                return Task.FromResult(new AiWriteResult("done", []));
            });
        }
        var site = (AiSiteLocation)loc;
        var remote = AiPaths.RemoteJoin(site.RemoteRoot, segs);
        if (await OnSiteAsync(site, location, call.Caller, r => r.StatAsync(remote, ct), ct) != null) throw new AiRefusedException(AiText.Exists);
        Take(call, DestinationKey.Remote(site.Site.Id, remote), $"{location} {Rel(segs)}");
        return new Prepared(request, async runCt =>
        {
            // One level at a time from the AI folder down, so nothing is made above it.
            await conns.UseAsync(site.Site, async r =>
            {
                for (var i = 1; i <= segs.Count; i++)
                    if (await r.StatAsync(AiPaths.RemoteJoin(site.RemoteRoot, segs.Take(i).ToArray()), runCt) == null)
                        await r.CreateDirectoryAsync(AiPaths.RemoteJoin(site.RemoteRoot, segs.Take(i).ToArray()), runCt);
                return 0;
            }, runCt, call.Caller.Identity.Label);
            return new AiWriteResult("done", []);
        });
    }

    // ---- rename (within one location, never over an existing target) ----

    private async Task<Prepared> PrepareRenameAsync(Call call, string location, string fromPath, string toPath, CancellationToken ct)
    {
        var (loc, fromSegs) = Resolve(location, fromPath);
        var toSegs = AiPaths.Segments(toPath, local: loc is AiLocalLocation);
        if (fromSegs.Count == 0 || toSegs.Count == 0) throw Outside();
        if (loc.ReadOnly) throw new AiRefusedException(AiText.ReadOnly);
        var request = new AiWriteRequest(call.Caller.Identity, "rename", Shown(location, fromSegs), Shown(location, toSegs), null, null, 0, 0, null);
        if (loc is AiLocalLocation local)
        {
            var from = Jailed(() => jail.ToPhysical(local.Folder, fromSegs));
            var to = Jailed(() => jail.ToPhysical(local.Folder, toSegs));
            Jailed(() => { jail.CheckWrite(from); jail.CheckWrite(to); return 0; });
            var st = jail.Stat(from) ?? throw new IOException(AiText.NotFound(location, fromPath));
            if (jail.Stat(to) != null) throw new AiRefusedException(AiText.Exists);
            Take(call, DestinationKey.Local(from), $"{location} {Rel(fromSegs)}", folder: st.IsFolder);
            Take(call, DestinationKey.Local(to), $"{location} {Rel(toSegs)}");
            return new Prepared(request, _ =>
            {
                jail.Move(from, to, overwrite: false);
                Logged(call.Caller, "RNTO", local, fromSegs, toSegs);
                return Task.FromResult(new AiWriteResult("done", []));
            });
        }
        var site = (AiSiteLocation)loc;
        var rFrom = AiPaths.RemoteJoin(site.RemoteRoot, fromSegs);
        var rTo = AiPaths.RemoteJoin(site.RemoteRoot, toSegs);
        var (fromSt, toSt) = await OnSiteAsync(site, location, call.Caller, async r => (await r.StatAsync(rFrom, ct), await r.StatAsync(rTo, ct)), ct);
        if (fromSt == null) throw new IOException(AiText.NotFound(location, fromPath));
        if (toSt != null) throw new AiRefusedException(AiText.Exists);
        Take(call, DestinationKey.Remote(site.Site.Id, rFrom), $"{location} {Rel(fromSegs)}", folder: fromSt.IsDirectory);
        Take(call, DestinationKey.Remote(site.Site.Id, rTo), $"{location} {Rel(toSegs)}");
        return new Prepared(request, async runCt =>
        {
            await conns.UseAsync(site.Site, async r => { await r.RenameAsync(rFrom, rTo, runCt); return 0; }, runCt, call.Caller.Identity.Label);
            return new AiWriteResult("done", []);
        });
    }

    // ---- delete (a file or an empty folder) ----

    private async Task<Prepared> PrepareDeleteAsync(Call call, string location, string path, CancellationToken ct)
    {
        var (loc, segs) = Resolve(location, path);
        if (segs.Count == 0) throw Outside();
        if (loc.ReadOnly) throw new AiRefusedException(AiText.ReadOnly);
        var request = new AiWriteRequest(call.Caller.Identity, "delete", Shown(location, segs), null, null, null, 0, 0, null);
        if (loc is AiLocalLocation local)
        {
            var phys = Jailed(() => jail.ToPhysical(local.Folder, segs));
            Jailed(() => { jail.CheckWrite(phys); return 0; });
            var st = jail.Stat(phys) ?? throw new IOException(AiText.NotFound(location, path));
            if (st.IsFolder && jail.ListAll(phys).Count > 0) throw new AiRefusedException(AiText.NotEmpty);
            Take(call, DestinationKey.Local(phys), $"{location} {Rel(segs)}", folder: st.IsFolder);
            return new Prepared(request, _ =>
            {
                if (st.IsFolder) jail.DeleteFolder(phys, recursive: false);
                else jail.DeleteFile(phys);
                Logged(call.Caller, st.IsFolder ? "RMD" : "DELE", local, segs);
                return Task.FromResult(new AiWriteResult("done", []));
            });
        }
        var site = (AiSiteLocation)loc;
        var remote = AiPaths.RemoteJoin(site.RemoteRoot, segs);
        var (rst, children) = await OnSiteAsync(site, location, call.Caller, async r =>
        {
            var s = await r.StatAsync(remote, ct);
            return (s, s is { IsDirectory: true } ? (await r.ListAsync(remote, ct)).Count(e => e.Name is not ("." or "..")) : 0);
        }, ct);
        if (rst == null) throw new IOException(AiText.NotFound(location, path));
        if (children > 0) throw new AiRefusedException(AiText.NotEmpty);
        Take(call, DestinationKey.Remote(site.Site.Id, remote), $"{location} {Rel(segs)}", folder: rst.IsDirectory);
        return new Prepared(request, async runCt =>
        {
            await conns.UseAsync(site.Site, async r =>
            {
                if (rst.IsDirectory) await r.DeleteDirectoryAsync(remote, recursive: false, runCt);
                else await r.DeleteFileAsync(remote, runCt);
                return 0;
            }, runCt, call.Caller.Identity.Label);
            return new AiWriteResult("done", []);
        });
    }
}
