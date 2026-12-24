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

    // Maritime sea-lane waypoints around Peninsular Malaysia (Selat Melaka -> Bawah Johor -> Laut China Selatan)
    // so routes to/from West Coast ports (Pulau Pinang, Langkawi, KL/Port Klang, Melaka) sail around Johor instead of cutting across land.
    private static readonly MapPoint[] MalaccaLaneNorthToSouth =
    [
        Project(99.55, 6.20),  // Off Langkawi
        Project(99.95, 5.25),  // Penang channel
        Project(100.35, 4.10), // Selat Melaka north (off Perak)
        Project(101.00, 3.00), // Selat Melaka mid (off Port Klang)
        Project(101.85, 2.05), // Selat Melaka south (off Melaka)
        Project(102.95, 1.35), // Off Batu Pahat / Kukup
    ];
    private static readonly MapPoint JohorSouth = Project(103.72, 1.21); // Bawah Johor / Selat Singapura (clear of Batam)
    private static readonly MapPoint JohorSouthEast = Project(104.45, 1.42); // Rounding SE Johor into South China Sea
    private static readonly MapPoint EastCoastTioman = Project(104.60, 2.85); // East Coast sea lane off Tioman
    private static readonly MapPoint EastCoastTerengganu = Project(104.20, 4.65); // Offshore Kuantan-Terengganu lane

    /// <summary>True when a point in Malaysia map space lies on the West Coast / Selat Melaka side of the Peninsula.</summary>
    public static bool IsWestCoast(MapPoint p)
    {
        if (p.X >= 310 || p.Y > 442) return false;
        // Spine from Kedah/Perak border (125, 180) down to Johor tip (249, 437).
        var spineX = 125.0 + (p.Y - 180.0) * 0.4825;
        return p.X < spineX;
    }

    private static bool IsEastCoastPeninsula(MapPoint p) => p.X < 340 && !IsWestCoast(p) && p.Y < 410;

    /// <summary>
    /// Ordered polyline points along a route from <paramref name="from"/> to <paramref name="to"/>.
    /// When <paramref name="seaLanes"/> is true (built-in Malaysia map), routes involving West Coast ports
    /// (Pulau Pinang, Langkawi, KL, Melaka) sail around southern Johor through the Strait of Malacca.
    /// Guaranteed symmetric: <c>Route(a, b)</c> is the exact reverse of <c>Route(b, a)</c>.
    /// </summary>
    public static IReadOnlyList<MapPoint> RoutePoints(MapPoint from, MapPoint to, bool seaLanes = true)
    {
        if (!seaLanes) return SampleQuadratic(from, to);

        var fromWest = IsWestCoast(from);
        var toWest = IsWestCoast(to);
        if (!fromWest && !toWest) return SampleQuadratic(from, to);

        // Build canonically from the West Coast endpoint (or northernmost if both West Coast) so a->b and b->a are exact reverses.
        bool reversed = false;
        MapPoint a = from, b = to;
        if (!fromWest && toWest) { (a, b) = (to, from); reversed = true; }
        else if (fromWest && toWest && from.Y > to.Y) { (a, b) = (to, from); reversed = true; }

        var anchors = new List<MapPoint> { a };
        if (fromWest && toWest)
        {
            // Both on the West Coast: follow Selat Melaka waypoints strictly between their Y coordinates.
            foreach (var wp in MalaccaLaneNorthToSouth)
                if (wp.Y > a.Y + 14 && wp.Y < b.Y - 14) anchors.Add(wp);
        }
        else
        {
            // West Coast (a) -> round south of Johor -> South China Sea -> East Coast or Borneo (b).
            foreach (var wp in MalaccaLaneNorthToSouth)
                if (wp.Y >= a.Y - 6) anchors.Add(wp);
            anchors.Add(JohorSouth);
            anchors.Add(JohorSouthEast);
            if (IsEastCoastPeninsula(b) && b.Y < 370)
            {
                anchors.Add(EastCoastTioman);
                if (b.Y < 265) anchors.Add(EastCoastTerengganu);
            }
            else if (b.X > 460)
                anchors.Add(new MapPoint((JohorSouthEast.X + b.X) * 0.48, Math.Min(JohorSouthEast.Y, b.Y) - 28));
        }
        anchors.Add(b);

        var smooth = SmoothPolyline(anchors);
        if (reversed) smooth.Reverse();
        return smooth;
    }

    private static List<MapPoint> SampleQuadratic(MapPoint from, MapPoint to, int steps = 24)
    {
        var c = Control(from, to);
        var pts = new List<MapPoint>(steps + 1);
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (double)steps;
            double a = (1 - t) * (1 - t), b = 2 * t * (1 - t), d = t * t;
            pts.Add(new(a * from.X + b * c.X + d * to.X, a * from.Y + b * c.Y + d * to.Y));
        }
        return pts;
    }

    /// <summary>Subdivides a waypoint polyline into a smooth Catmull-Rom curve passing through every waypoint.</summary>
    private static List<MapPoint> SmoothPolyline(IReadOnlyList<MapPoint> pts, int perSegment = 8)
    {
        if (pts.Count <= 2) return [.. pts];
        var result = new List<MapPoint>((pts.Count - 1) * perSegment + 1);
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var p0 = pts[Math.Max(0, i - 1)];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = pts[Math.Min(pts.Count - 1, i + 2)];
            for (var s = 0; s < perSegment; s++)
            {
                var t = s / (double)perSegment;
                var t2 = t * t;
                var t3 = t2 * t;
                var x = 0.5 * ((2 * p1.X) + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
                var y = 0.5 * ((2 * p1.Y) + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                result.Add(new(x, y));
            }
        }
        result.Add(pts[^1]);
        return result;
    }

    /// <summary>The point at <paramref name="t"/> (0 = from, 1 = to) along a route (arc-length parameterized).</summary>
    public static MapPoint At(MapPoint from, MapPoint to, double t, bool seaLanes = true)
    {
        t = double.IsNaN(t) ? 0 : Math.Clamp(t, 0, 1);
        if (t <= 0) return from;
        if (t >= 1) return to;
        if (!seaLanes || (!IsWestCoast(from) && !IsWestCoast(to)))
        {
            var c = Control(from, to);
            double a = (1 - t) * (1 - t), b = 2 * t * (1 - t), d = t * t;
            return new(a * from.X + b * c.X + d * to.X, a * from.Y + b * c.Y + d * to.Y);
        }
        var pts = RoutePoints(from, to, seaLanes: true);
        return SampleByArcLength(pts, t);
    }

    /// <summary>Travel direction along the route at <paramref name="t"/>: <c>Dir</c> (+1 east / -1 west) and bow pitch <c>Angle</c> (radians).</summary>
    public static (int Dir, double Angle) Heading(MapPoint from, MapPoint to, double t, bool goingForward = true, bool seaLanes = true)
    {
        var t0 = Math.Clamp(t - 0.015, 0, 1);
        var t1 = Math.Clamp(t + 0.015, 0, 1);
        if (t1 - t0 < 1e-4) return (to.X >= from.X ? 1 : -1, 0);
        var a = At(from, to, t0, seaLanes);
        var b = At(from, to, t1, seaLanes);
        var dx = goingForward ? b.X - a.X : a.X - b.X;
        var dy = goingForward ? b.Y - a.Y : a.Y - b.Y;
        if (Math.Abs(dx) < 1e-4 && Math.Abs(dy) < 1e-4) return (to.X >= from.X ? 1 : -1, 0);
        var dir = dx >= 0 ? 1 : -1;
        // Keep ships upright: when sailing west (dir == -1), mirror X and rotate relative to -X axis.
        var angle = dir >= 0 ? Math.Atan2(dy, dx) : Math.Atan2(dy, -dx);
        return (dir, dir >= 0 ? angle : -angle);
    }

    private static MapPoint SampleByArcLength(IReadOnlyList<MapPoint> pts, double t)
    {
        if (pts.Count == 0) return default;
        if (pts.Count == 1) return pts[0];
        var cum = new double[pts.Count];
        for (var i = 1; i < pts.Count; i++)
            cum[i] = cum[i - 1] + double.Hypot(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y);
        var total = cum[^1];
        if (total < 1e-6) return pts[0];
        var target = t * total;
        for (var i = 1; i < pts.Count; i++)
        {
            if (cum[i] >= target)
            {
                var seg = cum[i] - cum[i - 1];
                var u = seg < 1e-6 ? 0 : (target - cum[i - 1]) / seg;
                return new(pts[i - 1].X + (pts[i].X - pts[i - 1].X) * u, pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * u);
            }
        }
        return pts[^1];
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
