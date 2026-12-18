using Ferry.Core.Storage;

namespace Ferry.Mobile.Services;

/// <summary>
/// Phone storage as one <see cref="CompositeFileSystem"/>: the granted folders the system still has (a folder revoked in
/// system settings disappears) plus the disk roots while All-files access is on. Rebuilt when access changes; each granted
/// folder keeps its <see cref="SafFileSystem"/> (and its id cache) across rebuilds. A folder seen earlier in this run that is
/// gone now (forgotten, revoked, its SD card out) stays known by name, so its transfers fail with "Ferry no longer has
/// access to &lt;folder&gt;." instead of "outside"; a granted folder whose top can't be found (SD card out) is left out
/// until the next change.
/// </summary>
public sealed class PhoneStorage
{
    private readonly IStorageAccess _access;
    private readonly Func<MobileSettings> _settings;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SafFileSystem> _saf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal); // root path → name
    private readonly LocalDiskFileSystem _disk = new();
    private CompositeFileSystem? _current;

    public PhoneStorage(IStorageAccess access, Func<MobileSettings> settings)
    {
        _access = access;
        _settings = settings;
        access.Changed += () =>
        {
            lock (_gate) _current = null;
            Changed?.Invoke();
        };
    }

    /// <summary>The roots changed (after the composite was rebuilt).</summary>
    public event Action? Changed;

    public CompositeFileSystem Current()
    {
        lock (_gate) return _current ??= Build();
    }

    private CompositeFileSystem Build()
    {
        var roots = new List<FsRoot>();
        var live = _access.PersistedTrees();
        foreach (var dropped in _saf.Keys.Where(k => live.All(t => t.Key != k)).ToList()) _saf.Remove(dropped);
        foreach (var t in live)
        {
            var path = PhonePaths.SafScheme + t.Key;
            _seen[path] = t.Name;
            if (!_saf.TryGetValue(t.Key, out var fs)) _saf[t.Key] = fs = new SafFileSystem(path, t.Uri, _access.Documents, t.Name);
            if (Reachable(t)) roots.Add(new FsRoot(path, t.Name, fs));
        }
        if (_access.AllFilesGranted)
            foreach (var (path, name) in _access.DiskRoots())
                roots.Add(new FsRoot(path.TrimEnd('/'), name, _disk));
        var gone = _seen.Where(s => roots.All(r => r.Path != s.Key)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        return new CompositeFileSystem(roots, gone);
    }

    /// <summary>The granted folder's top can be found (false while its SD card is out). A revoked grant counts as
    /// reachable here: its calls fail with the access message, and the system drops it from the list.</summary>
    private bool Reachable(GrantedTree t)
    {
        try { _access.Documents.Root(t.Uri); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception) { return true; }
    }

    /// <summary>The settings without folders the system no longer grants; a default download folder inside one is cleared.</summary>
    public MobileSettings Pruned(MobileSettings s)
    {
        var live = _access.PersistedTrees();
        var roots = Current().Roots;
        var download = s.DefaultDownloadRoot is { } d && roots.Any(r => d == r.Path || d.StartsWith(r.Path + "/", StringComparison.Ordinal)) ? d : null;
        return s with { Trees = [.. live], DefaultDownloadRoot = download };
    }
}
