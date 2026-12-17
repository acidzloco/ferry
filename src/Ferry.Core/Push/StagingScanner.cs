using Ferry.Core.Server;

namespace Ferry.Core.Push;

public sealed record StagedFile(string FullPath, string RelativePath, long Size, DateTime LastWriteUtc);

/// <summary>
/// Decides which files in a staging folder are ready to push. A file is ready when it is not ignored (partials,
/// temp files, dot-files, Hidden+System, links), lies inside the folder's real path, has no push mark for this
/// version other than InProgress or Asked, is not being written by Ferry's server, is not held as an incomplete server upload
/// (unless the owner pressed Push anyway), has kept its size and last-write for <see cref="StableFor"/> as seen by
/// this scanner, and can be opened exclusively. Thread-safe.
/// </summary>
public sealed class StagingScanner(string stagingRoot, PushRecord record, TimeProvider time)
{
    public static readonly TimeSpan StableFor = TimeSpan.FromSeconds(5);

    private readonly string _root = Path.GetFullPath(stagingRoot).TrimEnd(Path.DirectorySeparatorChar);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (long Size, DateTime LastWrite, DateTimeOffset Since)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _writing = new(StringComparer.OrdinalIgnoreCase);

    private int _pending;

    public string Root => _root;

    /// <summary>Files the last <see cref="Ready"/> saw that may become ready soon (settling, being written, open).</summary>
    public int Pending => Volatile.Read(ref _pending);

    public static bool IsIgnored(string name, FileAttributes a) =>
        name.StartsWith('.')
        || name.EndsWith(".ferrypart", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
        || (a & FileAttributes.ReparsePoint) != 0
        || (a & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System);

    // Versions that had already failed when this run started: offered once more, so an earlier run's failure is
    // tried again (and shows up again) instead of being forgotten. Keyed rel|size|last-write.
    private readonly HashSet<string> _retryOnce = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Offers each version marked Failed in the record right now once more (call once, at start).</summary>
    public void RetryEarlierFailures()
    {
        lock (_lock)
            foreach (var e in record.Entries.Where(e => e.Mark == PushMark.Failed))
                _retryOnce.Add(Key(e.RelativePath, e.Size, e.LastWriteUtc));
    }

    private static string Key(string rel, long size, DateTime lastWriteUtc) => $"{PushRecord.Norm(rel)}|{size}|{lastWriteUtc.Ticks}";

    /// <summary>Files ready to push, oldest last-write first.</summary>
    public IReadOnlyList<StagedFile> Ready()
    {
        var now = time.GetUtcNow();
        var ready = new List<StagedFile>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = 0;
        foreach (var f in Candidates())
        {
            present.Add(f.RelativePath);
            bool stable;
            lock (_lock)
            {
                if (!_seen.TryGetValue(f.RelativePath, out var s) || s.Size != f.Size || s.LastWrite != f.LastWriteUtc)
                    _seen[f.RelativePath] = s = (f.Size, f.LastWriteUtc, now);
                stable = now - s.Since >= StableFor && !_writing.Contains(f.RelativePath);
            }
            if (!stable) { pending++; continue; }
            if (record.Get(f.RelativePath) is { Mark: PushMark.Incomplete }) continue;
            if (record.GetVersion(f.RelativePath, f.Size, f.LastWriteUtc) is { Mark: not (PushMark.InProgress or PushMark.Asked) } m
                && !(m.Mark == PushMark.Failed && RetryOnce(f))) continue;
            if (!CanOpenExclusively(f.FullPath)) { pending++; continue; }
            ready.Add(f);
        }
        Volatile.Write(ref _pending, pending);
        lock (_lock)
            foreach (var gone in _seen.Keys.Where(k => !present.Contains(k)).ToList()) _seen.Remove(gone);
        return ready.OrderBy(f => f.LastWriteUtc).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private bool RetryOnce(StagedFile f)
    {
        lock (_lock) return _retryOnce.Remove(Key(f.RelativePath, f.Size, f.LastWriteUtc));
    }

    /// <summary>Incomplete server uploads waiting for the phone to finish (or for Push anyway).</summary>
    public IReadOnlyList<StagedFile> Held() =>
        Candidates().Where(f => record.Get(f.RelativePath) is { Mark: PushMark.Incomplete }).ToList();

    public void OnServerWrite(FileWriteEvent e)
    {
        if (Relative(e.PhysicalPath) is not { } rel) return;
        switch (e.Stage)
        {
            case FileWriteStage.Started:
                lock (_lock) _writing.Add(rel);
                break;
            case FileWriteStage.Completed:
                lock (_lock) { _writing.Remove(rel); _seen.Remove(rel); } // the 5 s start from now
                if (record.Get(rel) is { Mark: PushMark.Incomplete })
                {
                    record.Remove(rel);
                    record.Save();
                }
                break;
            case FileWriteStage.Incomplete:
                lock (_lock) _writing.Remove(rel);
                var fi = new FileInfo(e.PhysicalPath);
                record.Set(new PushEntry(rel, fi.Exists ? fi.Length : 0, fi.Exists ? fi.LastWriteTimeUtc : default,
                    PushMark.Incomplete, time.GetUtcNow(), "upload to Ferry did not finish"));
                record.Save();
                break;
        }
    }

    /// <summary>The owner's "Push anyway" for a held incomplete upload.</summary>
    public void PushAnyway(string rel)
    {
        if (record.Get(rel) is not { Mark: PushMark.Incomplete }) return;
        record.Remove(rel);
        record.Save();
    }

    private string? Relative(string physical)
    {
        string full;
        try { full = Path.GetFullPath(physical); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return PushRecord.Norm(full[(_root.Length + 1)..]);
    }

    private int _walks;

    /// <summary>How many times the staging folder has been walked (diagnostics: walks are disk work).</summary>
    internal int Walks => Volatile.Read(ref _walks);

    private IEnumerable<StagedFile> Candidates()
    {
        Interlocked.Increment(ref _walks);
        if (!Directory.Exists(_root)) yield break;
        string realRoot;
        try { realRoot = ShareRoot.RealPath(_root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { yield break; }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        foreach (var path in Directory.EnumerateFiles(_root, "*", options))
        {
            var rel = PushRecord.Norm(path[(_root.Length + 1)..]);
            if (rel.Split('/').Any(seg => seg.StartsWith('.'))) continue; // dot-files and dot-folders
            FileInfo fi;
            try
            {
                fi = new FileInfo(path);
                if (!fi.Exists || IsIgnored(fi.Name, fi.Attributes)) continue;
                var realDir = ShareRoot.RealPath(fi.DirectoryName!);
                if (!string.Equals(realDir, realRoot, StringComparison.OrdinalIgnoreCase)
                    && !realDir.StartsWith(realRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue; // reached through a link: outside staging
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            yield return new StagedFile(path, rel, fi.Length, fi.LastWriteTimeUtc);
        }
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
