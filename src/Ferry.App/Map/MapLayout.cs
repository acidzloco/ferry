namespace Ferry.App.Map;

/// <summary>A place a device can be put at.</summary>
public sealed record PortSlot(string Place, MapPoint At, bool IsGold = false);

/// <summary>A place written on the built-in map, device or not. The name goes from <paramref name="At"/> toward
/// (<paramref name="DirX"/>, <paramref name="DirY"/>).</summary>
public sealed record PlaceName(string Name, MapPoint At, int DirX, int DirY, bool IsGold = false);

/// <summary>Map space to the control: <c>screen = map * Scale + Offset</c>.</summary>
public readonly record struct MapView(double Scale, double OffsetX, double OffsetY);

/// <summary>Where things go on the map. Pure maths in map space; no UI types.</summary>
public static class MapLayout
{
    public const double Width = 1060, Height = 620;
    public const int MaxPerRoute = 3;

    // Routes bend toward open water (Laut China Selatan), so a ferry between two ports of one coast stays at sea.
    private static readonly MapPoint OpenSea = new(560, 330);
    private const double Bend = 0.18;

    /// <summary>The default ports, in the order devices take them. All face Laut China Selatan (Sibu by its river).</summary>
    public static IReadOnlyList<PortSlot> Slots { get; } =
    [
        new("Kuantan", Project(103.35, 3.82)),
        new("Labuan", Project(115.24, 5.28), IsGold: true),
        new("Kuching", Project(110.35, 1.72)),
        new("Kota Kinabalu", Project(116.06, 5.98)),
        new("Johor", Project(103.90, 1.44)),
        new("Bintulu", Project(113.03, 3.17)),
        new("Kuala Terengganu", Project(103.14, 5.33)),
        new("Miri", Project(113.99, 4.39)),
        new("Kota Bharu", Project(102.24, 6.18)),
        new("Kudat", Project(116.84, 6.89)),
        new("Mersing", Project(103.84, 2.43)),
        new("Sibu", Project(111.82, 2.30)),
    ];

    /// <summary>KLCC, Gunung Kinabalu and the name of the sea on the built-in map: cards stay off them.</summary>
    public static IReadOnlyList<(double X, double Y, double Width, double Height)> Landmarks { get; } = [(134, 310, 24, 36), (872, 184, 42, 26), (400, 188, 140, 24)];

    /// <summary>Names always on the built-in map. Labuan's is left out while a device's port there carries it.</summary>
    public static IReadOnlyList<PlaceName> Places { get; } =
    [
        new("Labuan", Project(115.24, 5.28), 0, 1, IsGold: true),
        new("Kuala Lumpur", Project(101.69, 3.14), 0, 1),
        new("Langkawi", Project(99.80, 6.42), 0, -1),
        new("Pulau Pinang", Project(100.28, 5.38), 0, 1),
    ];

    /// <summary>Roughly Kalimantan and Sumatra: a device's card there would look as if the device were abroad.</summary>
    public static IReadOnlyList<(double X, double Y, double Width, double Height)> Abroad { get; } =
    [
        (505, 455, 555, 165), (715, 428, 345, 192), (790, 362, 270, 258), (850, 305, 210, 315),
        (-20, 370, 100, 250), (80, 425, 90, 195), (170, 475, 105, 145),
    ];

    /// <summary>Longitude/latitude to map space; the same projection as tools/make_malaysia_map.py.</summary>
    private static MapPoint Project(double lon, double lat) => new(36 + (lon - 99.4) * 49.5, 130 + (7.5 - lat) * 49.5);

    /// <summary>Gives each device a slot: this device (<see cref="Guid.Empty"/>) its home port, saved devices the port they
    /// had, new ones the next free. Devices beyond the last port are left out (they are only in the list).</summary>
    public static IReadOnlyDictionary<Guid, int> Assign(IReadOnlyList<Guid> sites, IReadOnlyDictionary<Guid, int> saved, bool phone)
    {
        var home = phone ? 1 : 0;
        var result = new Dictionary<Guid, int> { [Guid.Empty] = home };
        var taken = new HashSet<int> { home };
        foreach (var id in sites)
            if (saved.TryGetValue(id, out var slot) && slot >= 0 && slot < Slots.Count && taken.Add(slot)) result[id] = slot;
        var next = 0;
        foreach (var id in sites)
        {
            if (result.ContainsKey(id)) continue;
            while (next < Slots.Count && taken.Contains(next)) next++;
            if (next == Slots.Count) break;
            taken.Add(next);
            result[id] = next;
        }
        return result;
    }

    /// <summary>The middle control point of a route (a quadratic curve), the same in both directions.</summary>
    public static MapPoint Control(MapPoint from, MapPoint to)
    {
        var mid = new MapPoint((from.X + to.X) / 2, (from.Y + to.Y) / 2);
        double dx = OpenSea.X - mid.X, dy = OpenSea.Y - mid.Y;
        var away = Math.Sqrt(dx * dx + dy * dy);
        if (away < 1) return mid;
        var length = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        var move = Math.Min(length * Bend, away) / away;
        return new(mid.X + dx * move, mid.Y + dy * move);
    }

    /// <summary>The point at <paramref name="t"/> (0 = from, 1 = to) along a route.</summary>
    public static MapPoint At(MapPoint from, MapPoint to, double t)
    {
        t = double.IsNaN(t) ? 0 : Math.Clamp(t, 0, 1);
        var c = Control(from, to);
        double a = (1 - t) * (1 - t), b = 2 * t * (1 - t), d = t * t;
        return new(a * from.X + b * c.X + d * to.X, a * from.Y + b * c.Y + d * to.Y);
    }

    /// <summary>Fills the whole control, cutting what doesn't fit (PC).</summary>
    public static MapView Cover(double w, double h) => Centred(Math.Max(w / Width, h / Height), w, h);

    /// <summary>All of Malaysia across the width (phone, narrow window). When the height cuts something, Malaysia itself
    /// (not the picture) is in the middle.</summary>
    public static MapView FitWidth(double w, double h)
    {
        var scale = w / Width;
        return h >= Height * scale ? Centred(scale, w, h) : new(scale, 0, Math.Clamp(h / 2 - LandMiddle * scale, h - Height * scale, 0));
    }
    private const double LandMiddle = 280;

    private static MapView Centred(double scale, double w, double h) => new(scale, (w - Width * scale) / 2, (h - Height * scale) / 2);

    /// <summary>At most <see cref="MaxPerRoute"/> ferries per direction; the rest become a count.</summary>
    public static (IReadOnlyList<MapFerry> Shown, IReadOnlyList<MapMore> More) Limit(IReadOnlyList<MapFerry> all)
    {
        var shown = new List<MapFerry>();
        var more = new List<MapMore>();
        foreach (var route in all.GroupBy(f => (f.From, f.To)))
        {
            shown.AddRange(route.Take(MaxPerRoute));
            var left = route.Count() - MaxPerRoute;
            if (left > 0) more.Add(new MapMore(route.Key.From, route.Key.To, left));
        }
        return (shown, more);
    }
}
