using Avalonia;

namespace Ferry.App.Map;

/// <summary>Finds room on the map for the device cards: close to their port, off the routes and never on each other.</summary>
public static class ChipLayout
{
    private static readonly double[] Distances = [26, 58, 96, 140, 190];

    /// <param name="abroad">Kept clear too; with <paramref name="mayGoAbroad"/> a card with no other room still goes there.</param>
    /// <returns>A place for each item, or null when there is no room (its port still opens it).</returns>
    public static Rect?[] Place(IReadOnlyList<(Point Port, Size Size)> items, Size area, IReadOnlyList<Rect> avoid,
        IReadOnlyList<Rect>? abroad = null, bool mayGoAbroad = false)
    {
        var used = avoid.Concat(items.Select(i => new Rect(i.Port.X - 11, i.Port.Y - 11, 22, 22))).ToList();
        var result = new Rect?[items.Count];
        foreach (var home in mayGoAbroad ? new[] { true, false } : [true])
        for (var n = 0; n < items.Count; n++)
        {
            if (result[n] != null) continue;
            var (port, size) = items[n];
            // Away from the sea first: the peninsula's cards go left, Borneo's go below or right.
            (double X, double Y)[] ways = port.X < area.Width * 0.42
                ? [(-1, 1), (-1, -1), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1)]
                : [(1, 1), (0, 1), (1, 0), (1, -1), (-1, 1), (0, -1), (-1, -1)];
            foreach (var spot in from d in Distances from w in ways select At(port, size, w, d))
            {
                if (spot.X < 8 || spot.Y < 8 || spot.Right > area.Width - 8 || spot.Bottom > area.Height - 8) continue;
                if (used.Any(u => u.Intersects(spot)) || (home && abroad?.Any(a => a.Intersects(spot)) == true)) continue;
                result[n] = spot;
                used.Add(spot.Inflate(6));
                break;
            }
        }
        return result;
    }

    private static Rect At(Point port, Size size, (double X, double Y) way, double distance)
    {
        double Edge(double at, double length, double w) => w switch { < 0 => at - distance - length, > 0 => at + distance, _ => at - length / 2 };
        return new Rect(new Point(Edge(port.X, size.Width, way.X), Edge(port.Y, size.Height, way.Y)), size);
    }
}
