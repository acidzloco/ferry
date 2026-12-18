using Ferry.Core.Storage;

namespace Ferry.Mobile.Services;

/// <summary>
/// Phone storage as one <see cref="CompositeFileSystem"/>: the granted folders the system still has (a folder revoked in
/// system settings disappears) plus the disk roots while All-files access is on. Rebuilt when access changes; each granted
/// folder keeps its <see cref="SafFileSystem"/> (and its id cache) across rebuilds.
/// </summary>
public sealed class PhoneStorage
{
    private readonly IStorageAccess _access;
    private readonly Func<MobileSettings> _settings;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SafFileSystem> _saf = new(StringComparer.Ordinal);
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
        foreach (var gone in _saf.Keys.Where(k => live.All(t => t.Key != k)).ToList()) _saf.Remove(gone);
        foreach (var t in live)
        {
            var path = PhonePaths.SafScheme + t.Key;
            if (!_saf.TryGetValue(t.Key, out var fs)) _saf[t.Key] = fs = new SafFileSystem(path, t.Uri, _access.Documents, t.Name);
            roots.Add(new FsRoot(path, t.Name, fs));
        }
        if (_access.AllFilesGranted)
            foreach (var (path, name) in _access.DiskRoots())
                roots.Add(new FsRoot(path.TrimEnd('/'), name, _disk));
        return new CompositeFileSystem(roots);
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
