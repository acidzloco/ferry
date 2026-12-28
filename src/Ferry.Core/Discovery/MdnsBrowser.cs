using System.Net;

namespace Ferry.Core.Discovery;

/// <summary>One Ferry host seen on the LAN. Names and ports come from the announcement; nothing here is trusted —
/// adding a site from it still pins the host's certificate on first connect and asks for the login.</summary>
public sealed record DiscoveredHost(
    string InstanceName,
    string Name,
    string HostName,
    string DeviceId,
    ushort FtpPort,
    ushort ScreenPort,
    IReadOnlyList<IPAddress> Addresses,
    DateTimeOffset LastSeen)
{
    /// <summary>Where it can be paired right now; 0 = its owner has not opened "Add device".</summary>
    public ushort PairPort { get; init; }
}

/// <summary>
/// Finds <c>_ferry._tcp</c> hosts on the LAN: asks every 30 s, assembles PTR → SRV → TXT → A, and forgets an entry
/// 3 × TTL after it was last announced (RFC 6762 §5.2, §10.1 — a goodbye, TTL 0, forgets it at once).
/// </summary>
public sealed class MdnsBrowser : IDisposable
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan SweepEvery = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromSeconds(3 * FerryService.DefaultTtl);

    private sealed class Seen
    {
        public required string Instance;
        public string? HostName;
        public ushort Port;
        public string? DeviceId;
        public string? Name;
        public ushort ScreenPort;
        public ushort PairPort;
        public ushort? TxtFtpPort;
        public DateTimeOffset LastSeen;
    }

    private readonly IMdnsTransport _transport;
    private readonly TimeProvider _time;
    private readonly string? _ownDeviceId;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Seen> _instances = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<IPAddress, DateTimeOffset>> _addresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<DiscoveredHost> _snapshot = [];
    private bool _started;
    private bool _disposed;

    /// <param name="ownDeviceId">This device's DeviceId (ADR 0001): its own announcement is left out of the list.</param>
    public MdnsBrowser(IMdnsTransport transport, TimeProvider? time = null, string? ownDeviceId = null)
    {
        _transport = transport;
        _time = time ?? TimeProvider.System;
        _ownDeviceId = ownDeviceId;
        _transport.Received += OnReceived;
    }

    public event Action? Changed;

    /// <summary>The hosts found, sorted by name then instance.</summary>
    public IReadOnlyList<DiscoveredHost> Hosts
    {
        get { lock (_gate) return _snapshot; }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        Query();
        _ = RunAsync();
    }

    /// <summary>Sends one PTR query for <c>_ferry._tcp.local</c>.</summary>
    public void Query()
    {
        var q = new MdnsMessage();
        q.Questions.Add(new DnsQuestion(FerryService.Type, DnsType.Ptr));
        try { _transport.Send(q.ToBytes()); }
        catch (System.Net.Sockets.SocketException) { /* offline, or iOS without the multicast right: ask again next time */ }
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            using var refresh = new PeriodicTimer(RefreshEvery, _time);
            using var sweep = new PeriodicTimer(SweepEvery, _time);
            var refreshNext = refresh.WaitForNextTickAsync(ct).AsTask();
            var sweepNext = sweep.WaitForNextTickAsync(ct).AsTask();
            while (!ct.IsCancellationRequested)
            {
                var done = await Task.WhenAny(refreshNext, sweepNext).ConfigureAwait(false);
                if (done == refreshNext)
                {
                    if (!await refreshNext.ConfigureAwait(false)) break;
                    Query();
                    refreshNext = refresh.WaitForNextTickAsync(ct).AsTask();
                }
                else
                {
                    if (!await sweepNext.ConfigureAwait(false)) break;
                    Sweep();
                    sweepNext = sweep.WaitForNextTickAsync(ct).AsTask();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Drops entries past <see cref="ForgetAfter"/>. Called by the timer; tests call it directly.</summary>
    internal void Sweep()
    {
        var now = _time.GetUtcNow();
        bool changed;
        lock (_gate)
        {
            var gone = _instances.Where(kv => now - kv.Value.LastSeen > ForgetAfter).Select(kv => kv.Key).ToList();
            foreach (var g in gone) _instances.Remove(g);
            foreach (var host in _addresses.Keys.ToList())
            {
                var map = _addresses[host];
                var current = Current(map, now);
                foreach (var addr in map.Keys.Except(current).ToList()) map.Remove(addr);
                if (map.Count == 0 || map.Values.All(until => now - until > ForgetAfter)) _addresses.Remove(host);
            }
            changed = Rebuild();
        }
        if (changed) Changed?.Invoke();
    }

    internal void OnReceived(ReceivedPacket packet)
    {
        if (_disposed) return;
        if (!MdnsMessage.TryParse(packet.Data, out var message)) return;
        var now = _time.GetUtcNow();
        var touched = false;
        lock (_gate)
        {
            foreach (var r in message.Records)
            {
                switch (r)
                {
                    case PtrRecord p when MdnsResponder.DnsEquals(p.Name, FerryService.Type):
                        if (p.Ttl == 0) { _instances.Remove(p.Target); touched = true; break; }
                        Touch(p.Target, now).LastSeen = now;
                        touched = true;
                        break;
                    case SrvRecord s when IsInstanceName(s.Name):
                        if (s.Ttl == 0) { _instances.Remove(s.Name); touched = true; break; }
                        var inst = Touch(s.Name, now);
                        inst.HostName = s.Target;
                        inst.Port = s.Port;
                        inst.LastSeen = now;
                        touched = true;
                        break;
                    case TxtRecord t when IsInstanceName(t.Name):
                        if (t.Ttl == 0) { _instances.Remove(t.Name); touched = true; break; }
                        var i = Touch(t.Name, now);
                        ApplyTxt(i, t.Values);
                        i.LastSeen = now;
                        touched = true;
                        break;
                    case ARecord a:
                        if (a.Ttl == 0)
                        {
                            if (_addresses.TryGetValue(a.Name, out var m0) && m0.Remove(a.Address)) touched = true;
                            break;
                        }
                        if (!_addresses.TryGetValue(a.Name, out var map)) _addresses[a.Name] = map = [];
                        map[a.Address] = now + TimeSpan.FromSeconds(a.Ttl);
                        touched = true;
                        break;
                }
            }
            if (!touched) return;
            touched = Rebuild();
        }
        if (touched) Changed?.Invoke();
    }

    private Seen Touch(string instance, DateTimeOffset now)
    {
        if (!_instances.TryGetValue(instance, out var s)) _instances[instance] = s = new Seen { Instance = instance, LastSeen = now };
        return s;
    }

    private void ApplyTxt(Seen s, IReadOnlyList<string> values)
    {
        s.PairPort = 0; // only there while the panel is open
        foreach (var v in values)
        {
            var eq = v.IndexOf('=');
            if (eq <= 0) continue;
            var key = v[..eq];
            var val = v[(eq + 1)..];
            switch (key)
            {
                case "id": if (val.Length > 0) s.DeviceId = val; break;
                case "name": if (val.Length > 0) s.Name = val; break;
                case "ftp": if (ushort.TryParse(val, out var fp)) s.TxtFtpPort = fp; break;
                case "screen": if (ushort.TryParse(val, out var sp)) s.ScreenPort = sp; break;
                case "pair": if (ushort.TryParse(val, out var pp)) s.PairPort = pp; break;
            }
        }
    }

    private static bool IsInstanceName(string name) =>
        name.EndsWith("." + FerryService.Type, StringComparison.OrdinalIgnoreCase);

    /// <summary>The addresses still announced; when all have run out, the last known ones, for as long as the host itself is remembered.</summary>
    private static List<IPAddress> Current(Dictionary<IPAddress, DateTimeOffset> map, DateTimeOffset now)
    {
        var live = map.Where(kv => now <= kv.Value).Select(kv => kv.Key).ToList();
        if (live.Count > 0 || map.Count == 0) return live;
        var last = map.Values.Max();
        return [.. map.Where(kv => kv.Value == last).Select(kv => kv.Key)];
    }

    /// <summary>Rebuilds the sorted snapshot from the raw records; true when the visible list changed.</summary>
    private bool Rebuild()
    {
        var now = _time.GetUtcNow();
        var list = new List<DiscoveredHost>();
        foreach (var s in _instances.Values)
        {
            if (now - s.LastSeen > ForgetAfter) continue;
            if (s.HostName == null || s.DeviceId == null) continue;
            if (_ownDeviceId != null && MdnsResponder.DnsEquals(s.DeviceId, _ownDeviceId)) continue;
            if (!_addresses.TryGetValue(s.HostName, out var map)) continue;
            var addrs = Current(map, now);
            if (addrs.Count == 0) continue;
            list.Add(new DiscoveredHost(s.Instance, s.Name ?? Label(s.Instance), s.HostName, s.DeviceId,
                s.TxtFtpPort ?? s.Port, s.ScreenPort, addrs, s.LastSeen) { PairPort = s.PairPort });
        }
        list.Sort((a, b) =>
        {
            var c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.InstanceName, b.InstanceName, StringComparison.OrdinalIgnoreCase);
        });
        var same = Same(_snapshot, list);
        if (!same) _snapshot = list;
        return !same;
    }

    private static bool Same(IReadOnlyList<DiscoveredHost> a, IReadOnlyList<DiscoveredHost> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.InstanceName != y.InstanceName || x.Name != y.Name || x.HostName != y.HostName || x.DeviceId != y.DeviceId ||
                x.FtpPort != y.FtpPort || x.ScreenPort != y.ScreenPort || x.PairPort != y.PairPort || x.LastSeen != y.LastSeen || !x.Addresses.SequenceEqual(y.Addresses))
                return false;
        }
        return true;
    }

    private static string Label(string instance)
    {
        var k = instance.IndexOf("." + FerryService.Type, StringComparison.OrdinalIgnoreCase);
        return k > 0 ? instance[..k] : instance;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _transport.Received -= OnReceived;
        _stop.Cancel();
        _stop.Dispose();
    }
}
