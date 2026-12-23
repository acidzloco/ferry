using System.Text.Json;
using System.Text.Json.Serialization;
using Ferry.Core.Remote;

namespace Ferry.Core.Sites;

/// <summary>Saved sites as JSON; passwords go to <see cref="ISecretStore"/> under "site:&lt;id&gt;".</summary>
public sealed class SiteStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _jsonPath;
    private readonly ISecretStore _secrets;
    private readonly Lock _lock = new();
    private List<Site> _sites;

    public SiteStore(string jsonPath, ISecretStore secrets)
    {
        _jsonPath = jsonPath;
        _secrets = secrets;
        _sites = File.Exists(jsonPath) ? JsonSerializer.Deserialize<List<Site>>(File.ReadAllText(jsonPath), Json) ?? [] : [];
    }

    public IReadOnlyList<Site> Sites { get { lock (_lock) return _sites.ToList(); } }

    /// <summary>A site was added, edited, removed or updated (raised after saving, outside the store's lock).</summary>
    public event Action? Changed;

    /// <summary>Adds a site, or replaces the one with <paramref name="id"/>.</summary>
    public Site Save(string name, ConnectionProfile profile, string? folder = null, Guid? id = null, int? screenPort = null,
        SiteKind? kind = null)
    {
        Site saved;
        lock (_lock)
        {
            var existing = id is { } g ? _sites.FirstOrDefault(s => s.Id == g) : null;
            var sameHost = existing != null && string.Equals(existing.ProfileWithoutSecret.Host, profile.Host, StringComparison.OrdinalIgnoreCase);
            var site = new Site(existing?.Id ?? Guid.NewGuid(), name, profile with { Password = null }, folder,
                existing?.LastRemotePath, existing?.LastLocalPath)
            {
                ScreenPort = screenPort ?? existing?.ScreenPort ?? Site.DefaultScreenPort,
                Kind = kind ?? existing?.Kind ?? SiteKind.PC,
                // The pin belongs to that PC: pointing the site at another host forgets it (no false "changed" alarm).
                ScreenFingerprint = sameHost ? existing!.ScreenFingerprint : null,
                // So do the paired device and its other addresses.
                DeviceId = sameHost ? existing!.DeviceId : null,
                OtherHosts = sameHost ? existing!.OtherHosts : null,
                // Push settings are edited with UpdatePush; an edit of the connection keeps them.
                StagingFolder = existing?.StagingFolder,
                PushTarget = existing?.PushTarget ?? Site.DefaultPushTarget,
                PushEnabled = existing?.PushEnabled ?? false,
                PushVerifyReadBack = existing?.PushVerifyReadBack ?? false,
                DropFolder = existing?.DropFolder ?? Site.DefaultDropFolder,
                // AI settings are edited with UpdateAi; an edit of the connection keeps them.
                AiEnabled = existing?.AiEnabled ?? false,
                AiRemoteFolder = existing?.AiRemoteFolder,
            };
            if (string.IsNullOrEmpty(profile.Password)) _secrets.Remove(Key(site.Id));
            else _secrets.Set(Key(site.Id), profile.Password);
            if (existing != null) _sites[_sites.IndexOf(existing)] = site; else _sites.Add(site);
            Persist();
            saved = site;
        }
        Changed?.Invoke();
        return saved;
    }

    /// <summary>The site a pairing made or refreshes: found by <paramref name="deviceId"/>, keeping the owner's own name,
    /// folder and other settings.</summary>
    public Site SavePaired(string deviceId, string name, SiteKind kind, ConnectionProfile profile, IReadOnlyList<string> otherHosts,
        int screenPort, string fingerprint)
    {
        Site saved;
        lock (_lock)
        {
            var i = _sites.FindIndex(s => s.DeviceId == deviceId);
            var before = i >= 0 ? _sites[i] : new Site(Guid.NewGuid(), name, profile, null, null, null);
            saved = before with
            {
                ProfileWithoutSecret = profile with { Password = null, PinnedFingerprint = fingerprint },
                Kind = kind, DeviceId = deviceId, OtherHosts = otherHosts, ScreenPort = screenPort, ScreenFingerprint = fingerprint,
            };
            if (string.IsNullOrEmpty(profile.Password)) _secrets.Remove(Key(saved.Id));
            else _secrets.Set(Key(saved.Id), profile.Password);
            if (i >= 0) _sites[i] = saved; else _sites.Add(saved);
            Persist();
        }
        Changed?.Invoke();
        return saved;
    }

    /// <summary>Puts a site back exactly as it was, password included.</summary>
    public void Restore(Site site, string? password)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(password)) _secrets.Remove(Key(site.Id));
            else _secrets.Set(Key(site.Id), password);
            var i = _sites.FindIndex(s => s.Id == site.Id);
            if (i >= 0) _sites[i] = site; else _sites.Add(site);
            Persist();
        }
        Changed?.Invoke();
    }

    public void Delete(Guid id)
    {
        lock (_lock)
        {
            if (_sites.RemoveAll(s => s.Id == id) == 0) return;
            _secrets.Remove(Key(id));
            Persist();
        }
        Changed?.Invoke();
    }

    /// <summary>The profile ready to connect, with its password re-attached.</summary>
    public ConnectionProfile Resolve(Site site) => site.ProfileWithoutSecret with
    {
        Password = _secrets.Get(Key(site.Id)),
        OtherHosts = site.DeviceId == null ? null : site.OtherHosts ?? [],
    };

    /// <summary>LAN discovery saw a paired device at a new home address (DHCP): try that first from now on. A false
    /// announcement costs a moment, no more: the pin still decides, and the old addresses stay.</summary>
    public void SeenAt(string deviceId, string host)
    {
        const int homeAddresses = 3;
        if (Sites.FirstOrDefault(s => s.DeviceId == deviceId) is not { } site || site.ProfileWithoutSecret.Host == host) return;
        string[] all = [host, .. site.Hosts.Where(h => h != host)];
        bool IsTailscale(string h) => System.Net.IPAddress.TryParse(h, out var ip) && Ferry.Core.Server.NetworkClassifier.IsTailscale(ip);
        string[] others = [.. all.Where(h => !IsTailscale(h)).Take(homeAddresses).Skip(1), .. all.Where(IsTailscale)];
        Update(site.Id, s => s with { ProfileWithoutSecret = s.ProfileWithoutSecret with { Host = host }, OtherHosts = others });
    }

    public void UpdatePin(Guid id, string fingerprint) =>
        Update(id, s => s with { ProfileWithoutSecret = s.ProfileWithoutSecret with { PinnedFingerprint = fingerprint } });

    /// <summary>Remote screen port and/or pinned certificate (null leaves a value as it is).</summary>
    public void UpdateScreen(Guid id, int? port = null, string? fingerprint = null, bool? muted = null, int? volume = null) =>
        Update(id, s => s with
        {
            ScreenPort = port ?? s.ScreenPort, ScreenFingerprint = fingerprint ?? s.ScreenFingerprint,
            ScreenMuted = muted ?? s.ScreenMuted, ScreenVolume = volume ?? s.ScreenVolume,
        });

    /// <summary>Where files dropped on the device go.</summary>
    public void UpdateDropFolder(Guid id, string folder) => Update(id, s => s with { DropFolder = folder });

    /// <summary>A PS5 site's push settings.</summary>
    public void UpdatePush(Guid id, string? stagingFolder, string pushTarget, bool enabled, bool verifyReadBack) =>
        Update(id, s => s with { StagingFolder = stagingFolder, PushTarget = pushTarget, PushEnabled = enabled, PushVerifyReadBack = verifyReadBack });

    /// <summary>Marks the site for AI helpers (or not). On needs a non-blank folder on the site.</summary>
    public void UpdateAi(Guid id, bool enabled, string? remoteFolder)
    {
        if (enabled && string.IsNullOrWhiteSpace(remoteFolder))
            throw new ArgumentException("AI helpers need a folder on this site.", nameof(remoteFolder));
        Update(id, s => s with { AiEnabled = enabled, AiRemoteFolder = string.IsNullOrWhiteSpace(remoteFolder) ? null : remoteFolder.Trim() });
    }

    public void UpdateLastPaths(Guid id, string? remote, string? local) =>
        Update(id, s => s with { LastRemotePath = remote, LastLocalPath = local });

    private void Update(Guid id, Func<Site, Site> change)
    {
        lock (_lock)
        {
            var i = _sites.FindIndex(s => s.Id == id);
            if (i < 0) return;
            _sites[i] = change(_sites[i]);
            Persist();
        }
        Changed?.Invoke();
    }

    private static string Key(Guid id) => $"site:{id}";

    private void Persist()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_jsonPath));
        if (dir != null) Directory.CreateDirectory(dir);
        var tmp = _jsonPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_sites, Json));
        File.Move(tmp, _jsonPath, overwrite: true);
    }
}
