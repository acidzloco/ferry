using Ferry.Core.Push;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App.Services;

/// <summary>
/// Runs one <see cref="PushService"/> per PS5 site that has a staging folder, keeps them in step with the saved
/// sites (a changed staging folder, target, verify option, name or connection recreates the service; Push on/off
/// is switched in place), and forwards Ferry's own server uploads to them.
/// </summary>
public sealed class PushHub : IAsyncDisposable
{
    private sealed record Entry(PushService Service, Site Site, ConnectionProfile Profile)
    {
        public bool SameSetup(Site s, ConnectionProfile p) =>
            s.StagingFolder == Site.StagingFolder && s.PushTarget == Site.PushTarget && s.PushVerifyReadBack == Site.PushVerifyReadBack
            && s.Name == Site.Name && p == Profile;
    }

    private readonly SiteStore _sites;
    private readonly SiteLeaseRegistry _leases;
    private readonly AppPaths _paths;
    private readonly Func<Site, ConnectionProfile> _profileFor;
    private readonly TimeProvider _time;
    private readonly Func<ConnectionProfile, IRemoteFileSystem>? _remoteFactory;
    private readonly Func<string, int, CancellationToken, Task<PreflightResult>>? _preflight;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly Dictionary<Guid, Entry> _entries = [];
    private FtpServer? _server;
    private readonly Ferry.Core.Ai.DestinationLocks? _locks;
    private bool _disposed;

    public PushHub(SiteStore sites, SiteLeaseRegistry leases, AppPaths paths, Func<Site, ConnectionProfile> profileFor, TimeProvider time,
        Func<ConnectionProfile, IRemoteFileSystem>? remoteFactory = null,
        Func<string, int, CancellationToken, Task<PreflightResult>>? preflight = null, Ferry.Core.Ai.DestinationLocks? locks = null)
    {
        _locks = locks;
        _remoteFactory = remoteFactory;
        _preflight = preflight;
        _sites = sites;
        _leases = leases;
        _paths = paths;
        _profileFor = profileFor;
        _time = time;
        foreach (var site in Wanted()) Add(site, profileFor(site));
        sites.Changed += OnSitesChanged;
    }

    public IReadOnlyList<PushService> Services
    {
        get { lock (_lock) return _entries.Values.OrderBy(e => e.Site.Name, StringComparer.CurrentCultureIgnoreCase).Select(e => e.Service).ToList(); }
    }

    public PushService? For(Guid siteId) { lock (_lock) return _entries.GetValueOrDefault(siteId)?.Service; }

    /// <summary>A service was added, removed or changed its status.</summary>
    public event Action? Changed;
    /// <summary>Push state changes, one line each.</summary>
    public event Action<string>? Log;

    /// <summary>Ferry's FTP server started (or stopped: null). Uploads into a staging folder reach its service.</summary>
    public void AttachServer(FtpServer? server)
    {
        lock (_lock)
        {
            if (_server != null) _server.FileWrite -= OnServerWrite;
            _server = server;
            if (server != null) server.FileWrite += OnServerWrite;
        }
    }

    /// <summary>Turns a PS5 site's Push on or off and keeps it for the next start (the service follows the saved site).
    /// Never on without a staging folder (sites made on the phone have none until edited on the PC).</summary>
    public void SetEnabled(Guid siteId, bool on)
    {
        if (_sites.Sites.FirstOrDefault(s => s.Id == siteId) is not { } site || site.PushEnabled == on) return;
        if (on && string.IsNullOrWhiteSpace(site.StagingFolder)) return; // a site made on the phone: set a staging folder first
        _sites.UpdatePush(siteId, site.StagingFolder, site.PushTarget, on, site.PushVerifyReadBack);
    }

    internal void OnServerWrite(FileWriteEvent e)
    {
        foreach (var s in Services) s.OnServerWrite(e); // each ignores paths outside its own staging folder
    }

    private IEnumerable<Site> Wanted() =>
        _sites.Sites.Where(s => s.Kind == SiteKind.PS5 && !string.IsNullOrWhiteSpace(s.StagingFolder));

    private void Add(Site site, ConnectionProfile profile)
    {
        var record = PushRecord.Load(_paths.PushRecord(site.Id));
        var scanner = new StagingScanner(site.StagingFolder!, record, _time);
        var service = new PushService(site, profile, _leases.Get(site.Id), record, scanner, _time, _remoteFactory, _preflight, _locks);
        service.Changed += () => Changed?.Invoke();
        service.Log += line => Log?.Invoke(line);
        lock (_lock) _entries[site.Id] = new Entry(service, site, profile);
        service.Start();
    }

    private void OnSitesChanged() => _ = RefreshAsync();

    /// <summary>Brings the services in line with the saved sites. Serialized; never throws.</summary>
    public async Task RefreshAsync()
    {
        await _refreshing.WaitAsync();
        try
        {
            if (_disposed) return;
            var wanted = Wanted().ToDictionary(s => s.Id);
            List<Entry> remove = [];
            List<(Site Site, ConnectionProfile Profile)> add = [];
            List<(PushService Service, bool On)> toggle = [];
            lock (_lock)
            {
                foreach (var (id, entry) in _entries)
                {
                    if (!wanted.TryGetValue(id, out var site)) { remove.Add(entry); continue; }
                    var profile = _profileFor(site);
                    if (!entry.SameSetup(site, profile))
                    {
                        remove.Add(entry);
                        add.Add((site, profile));
                    }
                    else if (entry.Site.PushEnabled != site.PushEnabled)
                    {
                        toggle.Add((entry.Service, site.PushEnabled));
                        _entries[id] = entry with { Site = site };
                    }
                }
                foreach (var (id, site) in wanted)
                    if (!_entries.ContainsKey(id)) add.Add((site, _profileFor(site)));
                foreach (var entry in remove) _entries.Remove(entry.Site.Id);
            }
            // The old service lets go of the PS5 and the record before its replacement starts.
            foreach (var entry in remove) await entry.Service.DisposeAsync();
            foreach (var (site, profile) in add) Add(site, profile);
            foreach (var (service, on) in toggle) await service.SetEnabledAsync(on);
        }
        catch (Exception e)
        {
            Log?.Invoke($"Push: could not apply the site changes ({e.Message})");
        }
        finally
        {
            _refreshing.Release();
        }
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        _sites.Changed -= OnSitesChanged;
        AttachServer(null);
        await _refreshing.WaitAsync();
        List<Entry> all;
        try
        {
            _disposed = true;
            lock (_lock)
            {
                all = _entries.Values.ToList();
                _entries.Clear();
            }
        }
        finally
        {
            _refreshing.Release();
        }
        foreach (var entry in all) await entry.Service.DisposeAsync(); // each pauses its file and releases the PS5
    }
}
