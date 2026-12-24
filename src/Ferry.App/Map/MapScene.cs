namespace Ferry.App.Map;

/// <summary>A point in map space (<see cref="MapLayout.Width"/> × <see cref="MapLayout.Height"/>), never in pixels.</summary>
public readonly record struct MapPoint(double X, double Y);

public enum DeviceLook { Pc, Phone, Ps5, Other }

/// <summary>A device on the map. <see cref="Guid.Empty"/> is this device. <paramref name="Place"/> is empty when the owner moved
/// the port or uses an own picture. <paramref name="ShipId"/> selects the ship sprite from the active fleet theme.</summary>
public sealed record MapPort(Guid Id, string Name, string Place, MapPoint At, DeviceLook Look, bool IsOnline, bool IsThisDevice, bool IsGold, string? ShipId = null);

/// <summary>One running file. <paramref name="Progress"/> is transferred ÷ total, or null when the size isn't known.</summary>
public sealed record MapFerry(Guid Id, Guid From, Guid To, double? Progress, string Label, string? ShipId = null);

/// <summary>Ferries left out on a route that already shows <see cref="MapLayout.MaxPerRoute"/>.</summary>
public sealed record MapMore(Guid From, Guid To, int Count);

/// <summary>Everything the map shows at one moment. <paramref name="Arrived"/>: files that just completed; when their ferry
/// leaves the scene its port gets a ring (a failed or cancelled one gets none).</summary>
public sealed record MapScene(IReadOnlyList<MapPort> Ports, IReadOnlyList<MapFerry> Ferries, IReadOnlyList<MapMore> More,
    IReadOnlySet<Guid>? Arrived = null)
{
    public static MapScene Empty { get; } = new([], [], []);
}
