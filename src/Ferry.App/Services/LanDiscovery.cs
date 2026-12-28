using System.Net;
using Ferry.Core.Discovery;
using Ferry.Screen.Auth;

namespace Ferry.App.Services;

/// <summary>
/// Publishes this PC as <c>_ferry._tcp</c> and watches the LAN for other Ferry hosts (design:
/// docs/superpowers/specs/2026-12-22-lan-discovery-design.md). Discovery is a hint only: a discovered host still
/// goes through the site editor and the first connect still pins the host's certificate.
/// With a null advertisement it only browses (the phone before it hosts anything).
/// </summary>
public sealed class LanDiscovery : IDisposable
{
    private readonly Func<IMdnsTransport> _transportFactory;
    private readonly TimeProvider _time;
    private readonly string? _ownDeviceId;
    private readonly Lock _gate = new();
    private IMdnsTransport? _transport;
    private MdnsAdvertisement? _ad;
    private MdnsResponder? _responder;
    private MdnsBrowser? _browser;
    private bool _started;
    private bool _disposed;

    /// <param name="advertisement">What to announce; null = browse only.</param>
    /// <param name="ownDeviceId">DeviceId to hide from the list (defaults to the advertisement's).</param>
    public LanDiscovery(MdnsAdvertisement? advertisement, TimeProvider? time = null, Func<IMdnsTransport>? transport = null,
        string? ownDeviceId = null)
    {
        _ad = advertisement;
        _ownDeviceId = ownDeviceId ?? advertisement?.DeviceId;
        _time = time ?? TimeProvider.System;
        _transportFactory = transport ?? (() => new UdpMdnsTransport());
    }

    /// <summary>Other Ferry hosts seen on the LAN (this PC left out). Empty until <see cref="Start"/>.</summary>
    public IReadOnlyList<DiscoveredHost> Hosts
    {
        get { lock (_gate) return _browser?.Hosts ?? []; }
    }

    public event Action? Changed;

    /// <summary>What this PC announces: the machine name, one LAN address, the FTP and screen ports (0 = screen off).</summary>
    public static MdnsAdvertisement Advertisement(string machineName, IEnumerable<IPAddress> addresses, int ftpPort, int screenPort,
        string deviceId)
    {
        var label = FerryService.SanitizeLabel(machineName);
        return new MdnsAdvertisement(label, label.ToLowerInvariant(), [.. addresses], (ushort)Math.Clamp(ftpPort, 0, 65535),
            (ushort)Math.Clamp(screenPort, 0, 65535), deviceId, machineName);
    }

    /// <summary>Opens the mDNS socket, announces this PC and starts browsing. Throws when the socket cannot be opened;
    /// the caller logs it and the app runs without discovery.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        var transport = _transportFactory();
        var browser = new MdnsBrowser(transport, _time, _ownDeviceId);
        browser.Changed += () => Changed?.Invoke();
        var responder = _ad != null ? new MdnsResponder(transport, _ad, _time) : null;
        lock (_gate)
        {
            _transport = transport;
            _browser = browser;
            _responder = responder;
        }
        responder?.Start();
        browser.Start();
    }

    /// <summary>Asks again right now (tests, or a user action later).</summary>
    public void Query()
    {
        MdnsBrowser? b;
        lock (_gate) b = _browser;
        b?.Query();
    }

    /// <summary>"Add device" opened (its port) or closed (0): the same announcement with or without the pairing port.</summary>
    public void AnnouncePairing(int port)
    {
        MdnsAdvertisement? ad;
        lock (_gate) ad = _ad;
        if (ad != null && ad.PairPort != port) Announce(ad with { PairPort = (ushort)port });
    }

    /// <summary>Starts, replaces or withdraws (null) the announcement on the running transport. Withdrawing says goodbye
    /// (TTL 0) so other hosts drop this one at once.</summary>
    public void Announce(MdnsAdvertisement? advertisement)
    {
        MdnsResponder? old = null, fresh = null;
        bool same;
        lock (_gate)
        {
            if (_disposed || !_started) return;
            old = _responder;
            _responder = null;
            same = _ad != null && advertisement != null && _ad.InstanceName == advertisement.InstanceName && _ad.HostName == advertisement.HostName;
            _ad = advertisement;
            if (advertisement != null && _transport != null) _responder = fresh = new MdnsResponder(_transport, advertisement, _time);
        }
        try { if (same) old?.Retire(); else old?.Dispose(); }
        catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
        fresh?.Start();
    }

    public void Dispose()
    {
        MdnsResponder? responder;
        MdnsBrowser? browser;
        IMdnsTransport? transport;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            responder = _responder;
            browser = _browser;
            transport = _transport;
            _responder = null;
            _browser = null;
            _transport = null;
        }
        try { responder?.Dispose(); } catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
        try { browser?.Dispose(); } catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
        try { transport?.Dispose(); } catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
    }
}
