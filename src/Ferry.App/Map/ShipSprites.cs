using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Ferry.Themes;

namespace Ferry.App.Map;

/// <summary>
/// Renders top-down ship SVG sprites from a <see cref="LoadedFleetTheme"/> directly onto an Avalonia
/// <see cref="DrawingContext"/>. Parsed shapes, brushes and pens are cached per theme+ship so 30 fps animation allocates
/// nothing per frame, and contributors can drop new SVGs into <c>themes/&lt;id&gt;/ships/</c> without C# changes.
/// </summary>
public static class ShipSprites
{
    private sealed record ParsedSprite(double ViewWidth, double ViewHeight, IReadOnlyList<DrawOp> Ops);

    private abstract record DrawOp;
    private sealed record GeometryOp(Geometry Geometry, IBrush? Fill, IPen? Stroke) : DrawOp;
    private sealed record RectOp(Rect Rect, double Rx, double Ry, IBrush? Fill, IPen? Stroke) : DrawOp;
    private sealed record CircleOp(Point Center, double Radius, IBrush? Fill, IPen? Stroke) : DrawOp;
    private sealed record LineOp(Point Start, Point End, IPen Stroke) : DrawOp;
    private sealed record TextOp(string Value, Point Origin, double FontSize, IBrush Fill, bool Bold) : DrawOp;

    private static readonly ConcurrentDictionary<string, ParsedSprite?> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, Bitmap?> Pictures = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Width of a side-view picture on the map at scale 1.0; the ship fills most of it.</summary>
    private const double PictureSize = 124;

    /// <summary>The space a ship takes around its position (which is the middle of its waterline), bow to the right.</summary>
    public static Rect Box(LoadedFleetTheme theme, string? shipId, string deviceKind, double scale)
    {
        var def = theme.ResolveShip(shipId, deviceKind);
        var s = scale * Math.Clamp(def.Scale, 0.5, 2.0);
        if (def.Art is not { } art) return new Rect(-28 * s, -14 * s, 56 * s, 28 * s);
        var b = art.Box is { Length: 4 } box ? box : [0.05, 0.1, 0.95, 0.9];
        var u = PictureSize * s;
        return new Rect((b[0] - 0.5) * u, (b[1] - art.Waterline) * u, (b[2] - b[0]) * u, (art.Waterline - b[1]) * u);
    }

    /// <summary>Where shells leave the ship, relative to its position, bow to the right.</summary>
    public static Point Muzzle(LoadedFleetTheme theme, string? shipId, string deviceKind, double scale)
    {
        var def = theme.ResolveShip(shipId, deviceKind);
        var s = scale * Math.Clamp(def.Scale, 0.5, 2.0);
        return def.Art is { Muzzle: { Length: 2 } m } art
            ? new Point((m[0] - 0.5) * PictureSize * s, (m[1] - art.Waterline) * PictureSize * s)
            : def.Art != null ? new Point(38 * s, -16 * s) : new Point(18 * s, -6 * s);
    }

    public static bool IsPicture(LoadedFleetTheme theme, string? shipId, string deviceKind) => theme.ResolveShip(shipId, deviceKind).Art != null;

    private static Bitmap? Picture(LoadedFleetTheme theme, ShipDefinition def) =>
        Pictures.GetOrAdd($"{theme.RootDirectory}|{theme.Manifest.Id}|{def.Sprite}", _ =>
        {
            try
            {
                if (theme.ReadAssetBytes(def.Sprite) is not { } bytes) return null;
                using var m = new MemoryStream(bytes);
                return new Bitmap(m);
            }
            catch (Exception) { return null; } // a broken picture in a theme pack: the built-in ship is drawn instead
        });

    /// <summary>Draws a ship centred on <paramref name="at"/>, bow pointing right (+X) when <paramref name="dir"/> is +1.</summary>
    public static bool Draw(DrawingContext ctx, LoadedFleetTheme theme, string? shipId, string deviceKind,
        Point at, double turn, int dir, double baseScale, IBrush? haloBrush = null, double opacity = 1.0)
    {
        var def = theme.ResolveShip(shipId, deviceKind);
        if (def.Art is { } art)
        {
            if (Picture(theme, def) is not { } picture) return false;
            var u = PictureSize * baseScale * Math.Clamp(def.Scale, 0.5, 2.0);
            using var fade = opacity < 0.99 ? ctx.PushOpacity(opacity) : default;
            using var place = ctx.PushTransform(Matrix.CreateScale(dir < 0 ? -1 : 1, 1) * Matrix.CreateRotation(turn) * Matrix.CreateTranslation(at.X, at.Y));
            using var smooth = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
            ctx.DrawImage(picture, new Rect(picture.Size), new Rect(-u / 2, -u * art.Waterline, u, u));
            return true;
        }
        var key = $"{theme.RootDirectory}|{theme.Manifest.Id}|{def.Id}|{def.Sprite}";
        var sprite = Cache.GetOrAdd(key, _ => LoadSprite(theme, def.Sprite));
        if (sprite == null) return false;

        var anchorX = def.Anchor is { Length: >= 2 } ? def.Anchor[0] : 0.5;
        var anchorY = def.Anchor is { Length: >= 2 } ? def.Anchor[1] : 0.5;
        // Scale 128-unit SVG into the map's visual footprint (~56 px at scale 1.0).
        var s = baseScale * Math.Clamp(def.Scale, 0.5, 2.0) * (56.0 / Math.Max(1, sprite.ViewWidth));
        var cx = sprite.ViewWidth * anchorX;
        var cy = sprite.ViewHeight * anchorY;

        using var op = opacity < 0.99 ? ctx.PushOpacity(opacity) : default;
        var transform = Matrix.CreateTranslation(-cx, -cy)
            * Matrix.CreateScale(s * (dir < 0 ? -1 : 1), s)
            * Matrix.CreateRotation(turn)
            * Matrix.CreateTranslation(at.X, at.Y);
        using var _ = ctx.PushTransform(transform);

        if (haloBrush != null && (theme.Manifest.Accessibility?.HighContrastOutlines ?? true))
        {
            var haloPen = new Pen(haloBrush, 6.0, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round);
            if (sprite.Ops.FirstOrDefault() is GeometryOp firstGeo)
                ctx.DrawGeometry(null, haloPen, firstGeo.Geometry);
            else if (sprite.Ops.FirstOrDefault() is RectOp firstRect)
                ctx.DrawRectangle(null, haloPen, firstRect.Rect, firstRect.Rx, firstRect.Ry);
        }

        foreach (var item in sprite.Ops)
        {
            switch (item)
            {
                case GeometryOp g:
                    ctx.DrawGeometry(g.Fill, g.Stroke, g.Geometry);
                    break;
                case RectOp r:
                    ctx.DrawRectangle(r.Fill, r.Stroke, r.Rect, r.Rx, r.Ry);
                    break;
                case CircleOp c:
                    ctx.DrawEllipse(c.Fill, c.Stroke, c.Center, c.Radius, c.Radius);
                    break;
                case LineOp l:
                    ctx.DrawLine(l.Stroke, l.Start, l.End);
                    break;
                case TextOp t:
                    var ft = new FormattedText(t.Value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(FontFamily.Default, FontStyle.Normal, t.Bold ? FontWeight.Bold : FontWeight.Normal),
                        t.FontSize, t.Fill);
                    ctx.DrawText(ft, new Point(t.Origin.X - ft.Width / 2, t.Origin.Y - ft.Height * 0.78));
                    break;
            }
        }
        return true;
    }

    /// <summary>Clears cached sprites (e.g. after editing a theme pack on disk).</summary>
    public static void ClearCache()
    {
        Cache.Clear();
        Pictures.Clear();
    }

    private static ParsedSprite? LoadSprite(LoadedFleetTheme theme, string relativeSpritePath)
    {
        var svg = theme.ReadAssetText(relativeSpritePath);
        if (string.IsNullOrWhiteSpace(svg)) return null;
        try
        {
            var doc = XDocument.Parse(svg);
            var root = doc.Root;
            if (root == null) return null;
            var (vw, vh) = ParseViewBox(root);
            var ops = new List<DrawOp>();
            foreach (var el in root.Descendants())
            {
                var name = el.Name.LocalName;
                var fill = ParseBrush(el.Attribute("fill")?.Value, defaultNone: name == "line");
                var stroke = ParsePen(el);
                switch (name)
                {
                    case "path":
                        if (el.Attribute("d")?.Value is { Length: > 0 } d)
                            ops.Add(new GeometryOp(Geometry.Parse(d), fill, stroke));
                        break;
                    case "polygon":
                        if (ParsePolygon(el.Attribute("points")?.Value) is { } poly)
                            ops.Add(new GeometryOp(poly, fill, stroke));
                        break;
                    case "rect":
                        var x = Num(el, "x");
                        var y = Num(el, "y");
                        var w = Num(el, "width");
                        var h = Num(el, "height");
                        var rx = Num(el, "rx");
                        var ry = el.Attribute("ry") != null ? Num(el, "ry") : rx;
                        if (w > 0 && h > 0) ops.Add(new RectOp(new Rect(x, y, w, h), rx, ry, fill, stroke));
                        break;
                    case "circle":
                        var r = Num(el, "r");
                        if (r > 0) ops.Add(new CircleOp(new Point(Num(el, "cx"), Num(el, "cy")), r, fill, stroke));
                        break;
                    case "line":
                        if (stroke != null)
                            ops.Add(new LineOp(new Point(Num(el, "x1"), Num(el, "y1")), new Point(Num(el, "x2"), Num(el, "y2")), stroke));
                        break;
                    case "text":
                        var val = el.Value?.Trim();
                        if (!string.IsNullOrEmpty(val) && fill != null)
                        {
                            var fs = Math.Max(4, Num(el, "font-size", 8));
                            var bold = string.Equals(el.Attribute("font-weight")?.Value, "bold", StringComparison.OrdinalIgnoreCase);
                            ops.Add(new TextOp(val, new Point(Num(el, "x"), Num(el, "y")), fs, fill, bold));
                        }
                        break;
                }
            }
            return ops.Count > 0 ? new ParsedSprite(vw, vh, ops) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (double W, double H) ParseViewBox(XElement root)
    {
        if (root.Attribute("viewBox")?.Value is { Length: > 0 } vb)
        {
            var parts = vb.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                && w > 0 && h > 0)
                return (w, h);
        }
        return (Math.Max(1, Num(root, "width", 128)), Math.Max(1, Num(root, "height", 128)));
    }

    private static StreamGeometry? ParsePolygon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var nums = raw.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (nums.Length < 6 || nums.Length % 2 != 0) return null;
        var g = new StreamGeometry();
        using var s = g.Open();
        for (var i = 0; i < nums.Length; i += 2)
        {
            if (!double.TryParse(nums[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(nums[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                return null;
            var pt = new Point(x, y);
            if (i == 0) s.BeginFigure(pt, true);
            else s.LineTo(pt);
        }
        s.EndFigure(true);
        return g;
    }

    private static double Num(XElement el, string attr, double fallback = 0) =>
        double.TryParse(el.Attribute(attr)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static IBrush? ParseBrush(string? value, bool defaultNone = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return defaultNone ? null : Brushes.Black;
        if (string.Equals(value, "none", StringComparison.OrdinalIgnoreCase)) return null;
        return Color.TryParse(value, out var c) ? new SolidColorBrush(c) : null;
    }

    private static IPen? ParsePen(XElement el)
    {
        var strokeBrush = ParseBrush(el.Attribute("stroke")?.Value, defaultNone: true);
        if (strokeBrush == null) return null;
        var width = Math.Max(0.2, Num(el, "stroke-width", 1.0));
        var join = el.Attribute("stroke-linejoin")?.Value?.ToLowerInvariant() switch
        {
            "round" => PenLineJoin.Round,
            "bevel" => PenLineJoin.Bevel,
            _ => PenLineJoin.Miter,
        };
        var cap = el.Attribute("stroke-linecap")?.Value?.ToLowerInvariant() switch
        {
            "round" => PenLineCap.Round,
            "square" => PenLineCap.Square,
            _ => PenLineCap.Flat,
        };
        DashStyle? dash = null;
        if (el.Attribute("stroke-dasharray")?.Value is { Length: > 0 } rawDash)
        {
            var vals = rawDash.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d / width : -1)
                .Where(d => d > 0)
                .ToArray();
            if (vals.Length > 0) dash = new DashStyle(vals, 0);
        }
        return new Pen(strokeBrush, width, dash, cap, join);
    }
}
