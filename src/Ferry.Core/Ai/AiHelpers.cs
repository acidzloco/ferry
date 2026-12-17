using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;

namespace Ferry.Core.Ai;

public sealed record AiPlace(string Location, string Kind, bool ReadOnly, bool Connected);
public sealed record AiDirEntry(string Name, bool Folder, long Size, DateTimeOffset? ModifiedUtc);
public sealed record AiListing(IReadOnlyList<AiDirEntry> Entries, bool More);
public sealed record AiTransferInfo(Guid Id, string Client, string Name, string Direction, string State, int Percent, string? Error);
public sealed record AiQueueStatus(IReadOnlyList<AiTransferInfo> Ai, int OwnerTransfers);
public sealed record AiServerStatus(bool Running, int Port, int Sessions);

/// <summary>
/// What an AI helper can do, tool by tool, with every rule of the design applied: the reach (named AI folders and AI
/// sites only), the jail, one popup per call (writes), destination locks, the audit. The MCP layer only translates.
/// </summary>
public sealed partial class AiHelpers(
    AiReach reach,
    AiSiteConnections conns,
    JailedFileSystem jail,
    DestinationLocks locks,
    IAiApprover approver,
    AiAudit audit,
    Func<AiServerStatus> server,
    Func<int> ownerTransfers,
    Func<IReadOnlyList<Site>> pushSites,
    WriteLog? writeLog,
    TimeProvider time)
{
    public const int MaxListing = 1000;

    public IReadOnlyList<AiPlace> ListSites(AiCaller c)
    {
        var places = reach.All().Select(l => l switch
        {
            AiLocalLocation local => new AiPlace(SafeText.Escape(l.Token), "Local", l.ReadOnly, Directory.Exists(local.Folder.Path)),
            AiSiteLocation site => new AiPlace(SafeText.Escape(l.Token), site.Site.Kind.ToString(), l.ReadOnly, conns.IsConnected(site.Site.Id)),
            _ => throw new InvalidOperationException(),
        }).ToList();
        audit.Call(c.Identity, "list_sites", null, "ok", $"{places.Count} places");
        return places;
    }

    public async Task<AiListing> ListDirAsync(AiCaller c, string location, string path, CancellationToken ct)
    {
        var where = $"{location} {path}";
        try
        {
            var listing = await ListAsync(c, location, path, ct);
            audit.Call(c.Identity, "list_dir", where, "ok", $"{listing.Entries.Count} entries{(listing.More ? " (more)" : "")}");
            return listing;
        }
        catch (Exception e) when (e is AiRefusedException or IOException)
        {
            audit.Call(c.Identity, "list_dir", where, e.Message);
            throw;
        }
    }

    private async Task<AiListing> ListAsync(AiCaller c, string location, string path, CancellationToken ct)
    {
        var loc = reach.Resolve(location);
        var segments = AiPaths.Segments(path, local: loc is AiLocalLocation);
        if (loc is AiLocalLocation local)
        {
            IReadOnlyList<Storage.FsEntry> entries;
            try { entries = jail.List(Jailed(() => jail.ToPhysical(local.Folder, segments))); }
            catch (UnauthorizedAccessException e) { throw Refusal(e); }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { throw new IOException(AiText.NotFound(location, path)); }
            return Cap(entries.Select(e => new AiDirEntry(SafeText.Escape(e.Name), e.IsFolder, e.IsFolder ? 0 : e.Size,
                e.ModifiedUtc is { } m ? new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Utc)) : null)));
        }
        var site = (AiSiteLocation)loc;
        var remotePath = AiPaths.RemoteJoin(site.RemoteRoot, segments);
        IReadOnlyList<Remote.RemoteEntry> list;
        try { list = await conns.UseAsync(site.Site, r => r.ListAsync(remotePath, ct), ct, c.Identity.Label); }
        catch (Exception e) when (e is not (AiRefusedException or OperationCanceledException))
        {
            throw new IOException(AiText.Unreachable(location)); // never the server's own text: it may carry the host or user
        }
        return Cap(list.Where(e => e.Name is not ("." or "..") && !e.Name.Contains('/'))
            .Select(e => new AiDirEntry(SafeText.Escape(e.Name), e.IsDirectory, e.IsDirectory ? 0 : e.Size, e.Modified)));
    }

    private static AiListing Cap(IEnumerable<AiDirEntry> entries)
    {
        var all = entries.OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.Ordinal).Take(MaxListing + 1).ToList();
        return all.Count > MaxListing ? new AiListing(all[..MaxListing], true) : new AiListing(all, false);
    }

    public AiQueueStatus QueueStatus(AiCaller c)
    {
        var ai = conns.Queues.SelectMany(q => q.Queue.Snapshot()).Select(i => new AiTransferInfo(i.Id, SafeText.Escape(i.AskedBy ?? "AI"),
            SafeText.Escape(i.Name), i.Direction.ToString(), i.State.ToString(),
            i.TotalBytes > 0 ? (int)Math.Clamp(i.TransferredBytes * 100 / i.TotalBytes, 0, 100) : 0,
            i.Error == null ? null : ErrorForAi(i.State, i.Failure))).ToList();
        var status = new AiQueueStatus(ai, ownerTransfers());
        audit.Call(c.Identity, "queue_status", null, "ok", $"{ai.Count} AI, {status.OwnerTransfers} owner");
        return status;
    }

    /// <summary>What the AI is told about an item's error: one of Ferry's fixed texts, never the exception's own (a
    /// connection error names the host and port, a host-key mismatch the fingerprints, a server reply the user).</summary>
    internal static string ErrorForAi(TransferState state, Exception? failure) => failure switch
    {
        ChangedSinceApprovalException => AiText.Changed,
        UnauthorizedAccessException { Message: AiText.ReadOnly or AiText.OutsideReach } u => u.Message,
        _ => state switch
        {
            TransferState.Failed => "failed",
            TransferState.Paused => "paused",
            TransferState.Cancelled => "cancelled",
            _ => "retrying",
        },
    };

    public AiServerStatus ServerStatus(AiCaller c)
    {
        var s = server();
        audit.Call(c.Identity, "server_status", null, "ok");
        return s;
    }

    /// <summary>The jail refuses with UnauthorizedAccessException; the AI gets the same plain refusal text.</summary>
    private static AiRefusedException Refusal(UnauthorizedAccessException e) =>
        new(e.Message == AiText.ReadOnly ? AiText.ReadOnly : AiText.OutsideReach);

    private static T Jailed<T>(Func<T> f)
    {
        try { return f(); }
        catch (UnauthorizedAccessException e) { throw Refusal(e); }
    }
}
