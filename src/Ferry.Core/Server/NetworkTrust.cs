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
/// Adapters from System.Net.NetworkInformation. Tailscale = the adapter named/described "Tailscale". Cached; rebuilt when
/// addresses change and at most every 30 s (a network's profile can change without an address change).
/// </summary>
public sealed class SystemAdapterLookup : IAdapterLookup, IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
    private readonly Func<string, NetworkProfile> _profile;
    private readonly Lock _gate = new();
    private Dictionary<IPAddress, AdapterInfo>? _byAddress;
    private DateTime _builtUtc;

    /// <param name="profileOf">Profile for an adapter id; null = Private for every adapter (platforms without a provider).</param>
    public SystemAdapterLookup(Func<string, NetworkProfile>? profileOf)
    {
        _profile = profileOf ?? (_ => NetworkProfile.Private);
        NetworkChange.NetworkAddressChanged += OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        lock (_gate) _byAddress = null;
    }

    public AdapterInfo? AdapterFor(IPAddress local)
    {
        local = NetworkClassifier.Normalize(local);
        lock (_gate)
        {
            if (_byAddress == null || DateTime.UtcNow - _builtUtc > MaxAge)
            {
                _byAddress = Build();
                _builtUtc = DateTime.UtcNow;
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
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var isTailscale = nic.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                || nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
            NetworkProfile profile;
            try { profile = _profile(nic.Id); }
            catch (Exception) { profile = NetworkProfile.Unknown; } // fail closed
            var info = new AdapterInfo(nic.Id, nic.Name, isTailscale, profile);
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    map[NetworkClassifier.Normalize(a.Address)] = info;
        }
        return map;
    }

    public void Dispose() => NetworkChange.NetworkAddressChanged -= OnChanged;
}
