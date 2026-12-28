using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ferry.Core.Server;

/// <summary>How far a connection is trusted. Plain FTP (no TLS) is only allowed for the first three.</summary>
public enum Trust { Local, Tailscale, HomeLan, Untrusted }

/// <summary>The operating system's label for a network (Windows: Public / Private / Domain).</summary>
public enum NetworkProfile { Unknown, Public, Private, Domain }

/// <param name="Id">Adapter id (Windows: the interface GUID, as NetworkInterface.Id gives it).</param>
public sealed record AdapterInfo(string Id, string Name, bool IsTailscale, NetworkProfile Profile);

/// <summary>Which network adapter owns a local address.</summary>
public interface IAdapterLookup
{
    AdapterInfo? AdapterFor(IPAddress local);
}

/// <summary>
/// Classifies a connection by where it arrived (the adapter of the local address) and who sent it:
/// Tailscale only on the real Tailscale adapter, home LAN only on Private/Domain networks, everything else untrusted.
/// </summary>
public sealed class NetworkTrust(IAdapterLookup adapters)
{
    private static readonly Lazy<NetworkTrust> SystemDefault = new(() => new NetworkTrust(new SystemAdapterLookup(null)));

    /// <summary>Uses this machine's adapters; profiles default to Private until a platform supplies real ones.</summary>
    public static NetworkTrust Default => SystemDefault.Value;

    /// <summary>Test aid: treat loopback like any other address.</summary>
    internal bool TreatLoopbackAsLocal { get; init; } = true;

    public Trust Classify(IPAddress local, IPAddress remote)
    {
        local = NetworkClassifier.Normalize(local);
        remote = NetworkClassifier.Normalize(remote);
        if (TreatLoopbackAsLocal && IPAddress.IsLoopback(remote) && IPAddress.IsLoopback(local)) return Trust.Local;
        if (adapters.AdapterFor(local) is not { } adapter) return Trust.Untrusted;
        if (adapter.IsTailscale) return NetworkClassifier.IsTailscale(remote) ? Trust.Tailscale : Trust.Untrusted;
        var privatePeer = NetworkClassifier.IsLan(remote) && !NetworkClassifier.IsTailscale(remote) && !IPAddress.IsLoopback(remote);
        return privatePeer && adapter.Profile is NetworkProfile.Private or NetworkProfile.Domain ? Trust.HomeLan : Trust.Untrusted;
    }

    public bool IsTrusted(IPAddress local, IPAddress remote) => Classify(local, remote) != Trust.Untrusted;
}

/// <summary>
/// Adapters from System.Net.NetworkInformation. Tailscale: see <see cref="IsTailscaleAdapter"/>. Cached; rebuilt when
/// addresses or availability change and at most every 5 s (a network's profile can change without an address change,
/// and Windows may still be "identifying" a new network when its address appears).
/// </summary>
public sealed class SystemAdapterLookup : IAdapterLookup, IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
    private readonly Func<IReadOnlyDictionary<string, NetworkProfile>>? _profiles;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Dictionary<IPAddress, AdapterInfo>? _byAddress;
    private long _builtAt;

    /// <param name="profiles">Snapshot of adapter id → profile, taken once per rebuild; an adapter missing from it is
    /// Unknown. Null = Private for every adapter (platforms without a provider).</param>
    public SystemAdapterLookup(Func<IReadOnlyDictionary<string, NetworkProfile>>? profiles, TimeProvider? time = null)
    {
        _profiles = profiles;
        _time = time ?? TimeProvider.System;
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnAvailability;
    }

    private void OnAvailability(object? sender, NetworkAvailabilityEventArgs e) => Invalidate();

    private void OnChanged(object? sender, EventArgs e) => Invalidate();

    /// <summary>Forget the cached adapters; the next lookup reads them (and their profiles) again.</summary>
    public void Invalidate()
    {
        lock (_gate) _byAddress = null;
    }

    public AdapterInfo? AdapterFor(IPAddress local)
    {
        local = NetworkClassifier.Normalize(local);
        lock (_gate)
        {
            if (_byAddress == null || _time.GetElapsedTime(_builtAt) > MaxAge)
            {
                _byAddress = Build();
                _builtAt = _time.GetTimestamp();
            }
            return _byAddress.GetValueOrDefault(local);
        }
    }

    private Dictionary<IPAddress, AdapterInfo> Build()
    {
        var map = new Dictionary<IPAddress, AdapterInfo>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return map; }
        IReadOnlyDictionary<string, NetworkProfile>? profiles = null;
        if (_profiles != null)
        {
            try { profiles = _profiles(); }
            catch (Exception) { profiles = new Dictionary<string, NetworkProfile>(); } // fail closed
        }
        foreach (var nic in nics)
        {
            try { Add(map, nic, profiles); }
            catch (Exception) { /* adapter vanished mid-read: leave it out (its addresses stay untrusted) */ }
        }
        return map;
    }

    private static void Add(Dictionary<IPAddress, AdapterInfo> map, NetworkInterface nic, IReadOnlyDictionary<string, NetworkProfile>? profiles)
    {
        if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) return;
        var addresses = nic.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToList();
        var isTailscale = IsTailscaleAdapter(nic.Name, nic.Description, addresses);
        var profile = profiles == null ? NetworkProfile.Private : profiles.GetValueOrDefault(nic.Id, NetworkProfile.Unknown);
        var info = new AdapterInfo(nic.Id, nic.Name, isTailscale, profile);
        foreach (var a in addresses)
            if (a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                map[NetworkClassifier.Normalize(a)] = info;
    }

    /// <summary>By its name; on Android every VPN is called "tun0", so there by the IPv6 range only Tailscale uses. Its
    /// IPv4 range is not proof: mobile carriers and other VPNs use it too.</summary>
    internal static bool IsTailscaleAdapter(string name, string description, IEnumerable<IPAddress> addresses) =>
        name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) || description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("tun", StringComparison.Ordinal)
            && addresses.Any(a => a.AddressFamily == AddressFamily.InterNetworkV6 && NetworkClassifier.IsTailscale(a));

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnAvailability;
    }
}
