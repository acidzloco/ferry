using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Ferry.App.Map;
using Ferry.App.Services;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Transfer;
using Ferry.Themes;

namespace Ferry.App.ViewModels;

/// <summary>What one device is doing. <paramref name="Progress"/> covers its running files (null = a size isn't known).</summary>
public sealed record DeviceActivity(int Running, int Waiting, int Failed, double BytesPerSecond, double? Progress, string Text)
{
    public static DeviceActivity None { get; } = new(0, 0, 0, 0, null, "");
}

/// <summary>
/// Turns what Ferry is really doing into a <see cref="MapScene"/> on each UI tick: one ferry per running file, at its real
/// percentage. A transfer on this device's own server has no size (FTP doesn't send it), so its ferry has no percentage.
/// </summary>
public sealed partial class MapViewModel : ObservableObject
{
    private readonly string _thisName;
    private readonly bool _phone;
    private readonly Func<IReadOnlyList<Site>> _sites;
    private readonly Func<IReadOnlyList<LiveTransfer>> _live;
    private readonly Func<IReadOnlyList<SessionInfo>> _sessions;
    private readonly Func<Guid, Presence> _presence;
    private readonly Func<IReadOnlyList<(Guid Id, string Name, SiteKind Kind, bool Online)>>? _extra;
    private IReadOnlyDictionary<Guid, int> _slots;
    private readonly OverviewMapStore? _store;
    private readonly LoadedFleetTheme _theme;
    private Dictionary<Guid, DeviceActivity> _activity = [];
    private HashSet<Guid> _sailing = [];

    /// <param name="store">The owner's map: ports the devices had last time and moved ports. New ports are kept there.</param>
    public MapViewModel(string thisName, bool phone, Func<IReadOnlyList<Site>> sites, Func<IReadOnlyList<LiveTransfer>> live,
        Func<IReadOnlyList<SessionInfo>> sessions, Func<Guid, Presence> presence, ITicker ticker,
        OverviewMapStore? store = null, Func<IReadOnlyList<(Guid Id, string Name, SiteKind Kind, bool Online)>>? extra = null,
        LoadedFleetTheme? theme = null)
    {
        _thisName = thisName;
        _phone = phone;
        _sites = sites;
        _live = live;
        _sessions = sessions;
        _presence = presence;
        _extra = extra;
        _store = store;
        _theme = theme ?? FleetThemeLoader.Default;
        _slots = store?.Slots ?? new Dictionary<Guid, int>();
        ticker.Tick += Refresh;
        Refresh();
    }

    public LoadedFleetTheme Theme => _theme;

    public static string DeviceKindOf(DeviceLook look) => look switch
    {
        DeviceLook.Pc => "desktop",
        DeviceLook.Phone => "phone",
        DeviceLook.Ps5 => "ps5",
        _ => "other",
    };

    public static string DeviceKindOf(SiteKind kind) => kind switch
    {
        SiteKind.PC => "desktop",
        SiteKind.Phone => "phone",
        SiteKind.PS5 => "ps5",
        _ => "other",
    };

    public ShipDefinition ResolveShip(Guid deviceId, DeviceLook look) =>
        _theme.ResolveShip(_store?.ShipOf(deviceId), DeviceKindOf(look));

    public ShipDefinition ResolveShip(Guid deviceId, SiteKind kind) =>
        _theme.ResolveShip(_store?.ShipOf(deviceId), DeviceKindOf(kind));

    /// <summary>This device is a phone (its home port is Labuan).</summary>
    public bool IsPhone => _phone;

    public MapScene Scene { get; private set => SetProperty(ref field, value); } = MapScene.Empty;
    [ObservableProperty] public partial double BytesPerSecond { get; private set; }
    /// <summary>"173.0 MB/s", "Under way" (moving, speed not known) or "Calm".</summary>
    [ObservableProperty] public partial string Headline { get; private set; } = "Calm";
    [ObservableProperty] public partial string SubLine { get; private set; } = "Nothing in transit";

    /// <summary>The map is being edited: nothing half-done is saved.</summary>
    public Func<bool> IsEditing { get; set; } = () => false;
    private IReadOnlyDictionary<Guid, int>? _keptSlots;

    /// <summary>Which port each device has now (kept between runs).</summary>
    public IReadOnlyDictionary<Guid, int> Slots => _slots;

    public DeviceActivity ActivityOf(Guid site) => _activity.GetValueOrDefault(site) ?? DeviceActivity.None;

    /// <summary>The site's saved address is <paramref name="ip"/> (a site saved by name never matches).</summary>
    public static bool IsAt(Site site, IPAddress ip) =>
        site.Hosts.Any(h => IPAddress.TryParse(h, out var host) && NetworkClassifier.Normalize(host).Equals(NetworkClassifier.Normalize(ip)));

    public void Refresh()
    {
        var sites = _sites();
        var extra = _extra?.Invoke() ?? [];
        var live = _live();
        var known = sites.Select(s => s.Id).ToHashSet();
        var slots = MapLayout.Assign([.. sites.Select(s => s.Id), .. extra.Select(e => e.Id)], _slots, _phone);
        if (slots.Count != _slots.Count || slots.Any(s => !_slots.TryGetValue(s.Key, out var v) || v != s.Value)) _slots = slots;
        if (_store != null && !ReferenceEquals(_slots, _keptSlots))
        {
            _store.Slots = _slots;
            if (!IsEditing()) _store.Save(); // else Done saves it, with the owner's changes
            _keptSlots = _slots;
        }

        var ports = new List<MapPort> { Port(Guid.Empty, _thisName, _phone ? DeviceLook.Phone : DeviceLook.Pc, true) };
        foreach (var s in sites)
            if (_slots.ContainsKey(s.Id))
                ports.Add(Port(s.Id, s.Name, s.Kind switch
                {
                    SiteKind.PC => DeviceLook.Pc, SiteKind.PS5 => DeviceLook.Ps5, SiteKind.Phone => DeviceLook.Phone, _ => DeviceLook.Other,
                }, _presence(s.Id) == Presence.Connected));
        foreach (var e in extra)
            if (_slots.ContainsKey(e.Id))
                ports.Add(Port(e.Id, e.Name, e.Kind switch
                {
                    SiteKind.PC => DeviceLook.Pc, SiteKind.PS5 => DeviceLook.Ps5, SiteKind.Phone => DeviceLook.Phone, _ => DeviceLook.Other,
                }, e.Online));

        var portShips = ports.ToDictionary(p => p.Id, p => p.ShipId);
        var ferries = live.Where(t => t.State == TransferState.Running && t.Site is { } id && known.Contains(id))
            .Select(t => new MapFerry(t.Id, t.Upload ? Guid.Empty : t.Site!.Value, t.Upload ? t.Site!.Value : Guid.Empty,
                t.Total > 0 ? Math.Clamp((double)t.Done / t.Total, 0, 1) : null, t.Name,
                portShips.GetValueOrDefault(t.Site!.Value))).ToList();
        foreach (var s in _sessions())
        {
            if (s.CurrentTransfer is not { Length: > 0 } what || sites.FirstOrDefault(x => IsAt(x, s.Remote.Address)) is not { } site) continue;
            var receiving = what[0] == '⬆'; // the other side uploads to this device
            ferries.Add(new MapFerry(s.Id, receiving ? site.Id : Guid.Empty, receiving ? Guid.Empty : site.Id, null, receiving ? "receiving" : "sending",
                portShips.GetValueOrDefault(site.Id)));
        }

        _activity = sites.ToDictionary(s => s.Id, s => Activity(s.Id, live, ferries));
        var arrived = live.Where(t => t.State == TransferState.Completed && _sailing.Contains(t.Id)).Select(t => t.Id).ToHashSet();
        _sailing = ferries.Select(f => f.Id).ToHashSet();
        var (shown, more) = MapLayout.Limit([.. ferries.Where(f => _slots.ContainsKey(f.From) && _slots.ContainsKey(f.To))]);
        if (!(Scene.Arrived ?? new HashSet<Guid>()).SetEquals(arrived) || !Scene.Ports.SequenceEqual(ports)
            || !Scene.Ferries.SequenceEqual(shown) || !Scene.More.SequenceEqual(more))
            Scene = new MapScene(ports, shown, more, arrived);

        BytesPerSecond = live.Sum(t => t.BytesPerSecond);
        var unsaved = live.Count(t => t.State == TransferState.Running && (t.Site is not { } id || !known.Contains(id)));
        Headline = BytesPerSecond >= 1 ? Format.Speed(BytesPerSecond) : ferries.Count + unsaved > 0 ? "Under way" : "Calm";
        SubLine = (ferries.Count, unsaved) switch
        {
            (0, 0) => "Nothing in transit",
            (0, 1) => "1 transfer to an unsaved device",
            (0, _) => $"{unsaved} transfers to an unsaved device",
            (1, _) => "1 ferry in transit",
            _ => $"{ferries.Count} ferries in transit",
        };
    }

    private MapPort Port(Guid id, string name, DeviceLook look, bool online)
    {
        var slot = MapLayout.Slots[_slots[id]];
        // A moved port, or one on the owner's picture, isn't Labuan or Kuching any more: it goes by its device's name.
        var moved = _store?.PortAt(id) is { } p ? new MapPoint(p.X * MapLayout.Width, p.Y * MapLayout.Height) : (MapPoint?)null;
        var renamed = moved != null || _store?.UseOwnPicture == true;
        var shipId = ResolveShip(id, look).Id;
        return new MapPort(id, name, renamed ? "" : slot.Place, moved ?? slot.At, look, online, id == Guid.Empty, slot.IsGold && !renamed, shipId);
    }

    private static DeviceActivity Activity(Guid site, IReadOnlyList<LiveTransfer> live, IReadOnlyList<MapFerry> ferries)
    {
        var mine = live.Where(t => t.Site == site).ToList();
        var sailing = ferries.Where(f => f.From == site || f.To == site).ToList();
        var running = mine.Where(t => t.State == TransferState.Running).ToList();
        var waiting = mine.Count(t => t.State is TransferState.Queued or TransferState.Paused or TransferState.NeedsDecision);
        var failed = mine.Count(t => t.State == TransferState.Failed);
        double? progress = sailing.Count > 0 && sailing.All(f => f.Progress != null)
            ? (double)running.Sum(t => t.Done) / Math.Max(1, running.Sum(t => t.Total)) : null;
        var parts = new List<string>();
        if (sailing.Count == 1)
        {
            var f = sailing[0];
            parts.Add(running.Count == 0 ? (f.From == site ? "Receiving a file" : "Sending a file")
                : (f.From == site ? "Receiving " : "Sending ") + f.Label);
        }
        else if (sailing.Count > 1) parts.Add($"{sailing.Count} files moving");
        if (waiting > 0) parts.Add($"{waiting} waiting");
        if (failed > 0) parts.Add($"{failed} failed");
        return new DeviceActivity(sailing.Count, waiting, failed, running.Sum(t => t.BytesPerSecond), progress, string.Join(" · ", parts));
    }
}
