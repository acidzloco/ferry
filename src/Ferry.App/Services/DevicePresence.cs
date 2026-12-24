using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Core.Sites;

namespace Ferry.App.Services;

/// <summary>Saved = Ferry doesn't know (never checked, or an address it won't check by itself).</summary>
public enum Presence { Saved, Connected, Offline }

/// <summary>
/// Which saved devices are alive now. In use beats everything; a PS5 is never probed (its server takes one connection)
/// and speaks through Push; LAN discovery counts; otherwise one short TCP connect with no login, only to LAN and
/// Tailscale addresses. Checks run every <see cref="Every"/> and only while <see cref="IsActive"/> (the page is shown).
/// </summary>
/// <param name="inUse">Browse is connected to it, or it has a session on this device's server.</param>
/// <param name="pushOnline">A PS5 as Push sees it; null = Push is off.</param>
public sealed class DevicePresence(Func<IReadOnlyList<Site>> sites, Func<Guid, bool> inUse, Func<Guid, bool?> pushOnline,
    Func<IReadOnlyList<DiscoveredHost>> found, TimeProvider time,
    Func<string, int, CancellationToken, Task<bool>>? probe = null,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(2);
    private const int MissesToOffline = 2;

    private sealed record Answer(string Host, int Port, bool Alive, int Misses);

    private readonly Func<string, int, CancellationToken, Task<bool>> _probe = probe ?? TcpProbeAsync;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve = resolve ?? Dns.GetHostAddressesAsync;
    private readonly ConcurrentDictionary<Guid, Answer> _answers = new();
    private readonly CancellationTokenSource _life = new();
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private int _checking;

    /// <summary>A device's state changed (any thread).</summary>
    public event Action? Changed;

    public Presence Of(Guid id)
    {
        if (sites().FirstOrDefault(s => s.Id == id) is not { } site) return Presence.Saved;
        if (inUse(id)) return Presence.Connected;
        if (site.Kind == SiteKind.PS5)
            return pushOnline(id) switch { true => Presence.Connected, false => Presence.Offline, null => Presence.Saved };
        if (IsFound(site)) return Presence.Connected;
        // An answer belongs to the address it came from: an edited site starts over.
        if (!_answers.TryGetValue(id, out var a) || a.Host != site.ProfileWithoutSecret.Host || a.Port != site.ProfileWithoutSecret.Port)
            return Presence.Saved;
        return a.Alive ? Presence.Connected : a.Misses >= MissesToOffline ? Presence.Offline : Presence.Saved;
    }

    private bool IsFound(Site site) => site.DeviceId is { } id && found().Any(h => h.DeviceId == id) || IsFoundAt(site);

    private bool IsFoundAt(Site site) => IPAddress.TryParse(site.ProfileWithoutSecret.Host, out var ip)
        ? found().Any(h => h.Addresses.Any(a => a.Equals(NetworkClassifier.Normalize(ip))))
        : found().Any(h => string.Equals(h.HostName.TrimEnd('.'), site.ProfileWithoutSecret.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase));

    /// <summary>True while the Overview / Home is on screen: checks at once, then every <see cref="Every"/>.</summary>
    public bool IsActive
    {
        get { lock (_gate) return _timer != null; }
        set
        {
            lock (_gate)
            {
                if (value == (_timer != null) || _life.IsCancellationRequested) return;
                if (value) _timer = time.CreateTimer(_ => _ = CheckNowAsync(), null, TimeSpan.Zero, Every);
                else
                {
                    _timer!.Dispose();
                    _timer = null;
                }
            }
        }
    }

    internal async Task CheckNowAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return; // the last round is still waiting for someone
        try
        {
            var list = sites();
            var before = list.ToDictionary(s => s.Id, s => Of(s.Id));
            await Task.WhenAll(list.Where(s => s.Kind != SiteKind.PS5 && !inUse(s.Id) && !IsFound(s)).Select(CheckAsync));
            foreach (var id in _answers.Keys.Where(id => sites().All(s => s.Id != id)).ToList()) _answers.TryRemove(id, out _);
            if (before.Any(b => Of(b.Key) != b.Value)) Changed?.Invoke();
        }
        catch (OperationCanceledException) { /* closing */ }
        finally { Volatile.Write(ref _checking, 0); }
    }

    private async Task CheckAsync(Site site)
    {
        var (host, port) = (site.ProfileWithoutSecret.Host, site.ProfileWithoutSecret.Port);
        var screenPort = SiteKinds.HasScreen(site.Kind) && site.ScreenPort > 0 && site.ScreenPort != port ? site.ScreenPort : (int?)null;
        var alive = false;
        var others = new List<Task<bool>>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        limit.CancelAfter(ConnectLimit);
        try
        {
            foreach (var other in site.OtherHosts ?? []) // a paired device: home and Tailscale, any one will do
                if (IPAddress.TryParse(other, out var o) && NetworkClassifier.IsLan(o))
                {
                    others.Add(_probe(other, port, limit.Token));
                    if (screenPort is { } sp) others.Add(_probe(other, sp, limit.Token));
                }
            var addresses = IPAddress.TryParse(host, out var ip) ? [ip] : await _resolve(host, limit.Token);
            if (addresses.Length > 0)
            {
                // Every address must be local, and the checked address is the one connected to (a name could change).
                if (!addresses.All(NetworkClassifier.IsLan)) return;
                alive = await _probe(addresses[0].ToString(), port, limit.Token);
                if (!alive && screenPort is { } sp)
                    others.Add(_probe(addresses[0].ToString(), sp, limit.Token));
            }
            alive |= (await Task.WhenAll(others)).Any(a => a);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException or IOException)
        {
            _life.Token.ThrowIfCancellationRequested();
        }
        _answers.AddOrUpdate(site.Id, _ => new(host, port, alive, alive ? 0 : 1), (_, old) =>
        {
            if (alive || old.Host != host || old.Port != port) return new(host, port, alive, alive ? 0 : 1);
            var misses = Math.Min(old.Misses + 1, MissesToOffline);
            return new(host, port, old.Alive && misses < MissesToOffline, misses);
        });
    }

    /// <summary>Whether something listens there. Closed at once: no login, nothing sent.</summary>
    internal static async Task<bool> TcpProbeAsync(string host, int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, ct);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; }
    }

    public void Dispose()
    {
        IsActive = false;
        _life.Cancel();
    }
}
