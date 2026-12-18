using Ferry.Core.Remote;

namespace Ferry.Core.Ai;

/// <summary>One file of a folder an AI asked to move, as listed before the owner's popup.</summary>
public sealed record AiTreeFile(string Relative, long Size, DateTimeOffset? LastWriteUtc);

/// <summary>A folder's files as listed before the popup: exactly this set is queued after Allow.</summary>
public sealed record AiTree(IReadOnlyList<AiTreeFile> Files, int LeftOut, long TotalBytes)
{
    public const int DefaultCap = 10_000;

    /// <summary>Walks <paramref name="physicalFolder"/> inside the AI folders. Never enters links/junctions; leaves out
    /// links, Hidden+System items and names that break the AI path rules (counted in <see cref="LeftOut"/>).</summary>
    /// <exception cref="AiRefusedException">More than <paramref name="cap"/> files.</exception>
    public static AiTree ListLocal(JailedFileSystem fs, string physicalFolder, int cap = DefaultCap)
    {
        var files = new List<AiTreeFile>();
        var leftOut = 0;
        long total = 0;
        var pending = new Stack<(string Physical, string Relative)>();
        pending.Push((physicalFolder, ""));
        while (pending.Count > 0)
        {
            var (folder, rel) = pending.Pop();
            foreach (var e in fs.ListAll(folder))
            {
                if (e.IsLink || e.IsProtected || !NameOk(e.Name, local: true)) { leftOut++; continue; }
                var r = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
                if (e.IsFolder) { pending.Push((e.Path, r)); continue; }
                if (files.Count == cap) throw new AiRefusedException(AiText.TooMany);
                files.Add(new AiTreeFile(r, e.Size, e.ModifiedUtc is { } m ? new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Utc)) : null));
                total += e.Size;
            }
        }
        return new AiTree(files, leftOut, total);
    }

    /// <summary>Walks <paramref name="remoteFolder"/> by our own paths (the server's FullPath is never used); names that
    /// break the AI path rules are left out.</summary>
    public static async Task<AiTree> ListRemoteAsync(IRemoteFileSystem remote, string remoteFolder, int cap, CancellationToken ct)
    {
        var files = new List<AiTreeFile>();
        var leftOut = 0;
        long total = 0;
        var pending = new Stack<(string Remote, string Relative)>();
        pending.Push((remoteFolder.Length > 1 ? remoteFolder.TrimEnd('/') : remoteFolder, ""));
        while (pending.Count > 0)
        {
            var (folder, rel) = pending.Pop();
            foreach (var e in await remote.ListAsync(folder, ct))
            {
                if (!NameOk(e.Name, local: false)) { leftOut++; continue; }
                var r = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
                var path = (folder == "/" ? "" : folder) + "/" + e.Name;
                if (e.IsDirectory) { pending.Push((path, r)); continue; }
                if (files.Count == cap) throw new AiRefusedException(AiText.TooMany);
                files.Add(new AiTreeFile(r, e.Size, e.Modified));
                total += e.Size;
            }
        }
        return new AiTree(files, leftOut, total);
    }

    private static bool NameOk(string name, bool local)
    {
        if (name.Contains('/')) return false;
        try { return AiPaths.Segments(name, local).Count == 1; }
        catch (AiRefusedException) { return false; }
    }
}
