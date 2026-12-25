using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Ferry.App.Map;

/// <summary>The pictures that stand still on the map: the ferry terminal at this device's port and the twin towers.
/// They are made by <c>tools/fleet/places.py</c>.</summary>
internal static class MapPlaces
{
    private const double TerminalWidth = 118, TerminalHeight = TerminalWidth * 322 / 482, TerminalWaterline = 0.856;

    private static readonly Lazy<Bitmap?> Terminal = new(() => Load("terminal")), Towers = new(() => Load("twin_towers"));

    /// <summary>The towers and their garden, in map space.</summary>
    public static readonly Rect TowersBox = new(123, 279, 46, 74);

    /// <summary>+1 when the open water at a port is to its right, else -1.</summary>
    public static int SeaSide(MapPoint port) => port.X < 400 && !MapLayout.IsWestCoast(port) ? 1 : -1;

    /// <summary>The terminal stands in the water beside its port, one end on the shore.</summary>
    public static Rect TerminalBox(Point port, int side, double k)
    {
        double w = TerminalWidth * k, h = TerminalHeight * k;
        return new Rect(side > 0 ? port.X - 4 * k : port.X + 4 * k - w, port.Y + 12 * k - h * TerminalWaterline, w, h);
    }

    /// <summary>How far from its port a ship lies at the end of the terminal.</summary>
    public static double Berth(double k) => (TerminalWidth + 54) * k;

    public static void DrawTerminal(DrawingContext ctx, Rect box, double k, double clock, bool animate)
    {
        if (Terminal.Value is not { } picture) return;
        using (ctx.PushOpacity(0.28)) // its shade on the water
            ctx.DrawEllipse(Brushes.Black, null, new Point(box.Center.X, box.Bottom - 5 * k), box.Width * 0.47, 5 * k);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            ctx.DrawImage(picture, new Rect(picture.Size), box);
        Lamp(0.686, 0.0125, Brushes.OrangeRed, 0);
        Lamp(0.952, 0.612, Brushes.Aquamarine, Math.PI);

        void Lamp(double x, double y, IBrush colour, double phase)
        {
            var glow = animate ? Math.Max(0, Math.Sin(clock * 2.4 + phase)) : 0.4;
            if (glow < 0.02) return;
            var at = new Point(box.X + x * box.Width, box.Y + y * box.Height);
            using (ctx.PushOpacity(0.3 * glow)) ctx.DrawEllipse(colour, null, at, 6.5 * k, 6.5 * k);
            using (ctx.PushOpacity(glow)) ctx.DrawEllipse(colour, null, at, 2.2 * k, 2.2 * k);
        }
    }

    public static void DrawTowers(DrawingContext ctx)
    {
        if (Towers.Value is not { } picture) return;
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            ctx.DrawImage(picture, new Rect(picture.Size), TowersBox);
    }

    private static Bitmap? Load(string name)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://Ferry.App/Assets/places/{name}.png"));
            return new Bitmap(stream);
        }
        catch (Exception) { return null; } // the map is still usable without it
    }
}
