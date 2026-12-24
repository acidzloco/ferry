using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

public readonly record struct GridRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double px, double py) =>
        Width > 0 && Height > 0 && px >= X && px <= X + Width && py >= Y && py <= Y + Height;
}

public sealed record NormalizedGridTile(
    MonitorEntry Monitor,
    GridRect Dest,
    GridRect Source);

/// <summary>
/// Arranges mixed-DPI monitors into a uniform-height row grid with small fixed gutters while preserving each
/// monitor's aspect ratio, crops each tile from the combined frame, and maps pointer coordinates back to exact
/// virtual-desktop host coordinates.
/// </summary>
public sealed class NormalizedGridLayout
{
    public const double DefaultGutter = 8.0;

    public NormalizedGridLayout(IReadOnlyList<NormalizedGridTile> tiles, int frameX, int frameY, int frameWidth, int frameHeight)
    {
        Tiles = tiles;
        FrameX = frameX;
        FrameY = frameY;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
    }

    public IReadOnlyList<NormalizedGridTile> Tiles { get; }
    public int FrameX { get; }
    public int FrameY { get; }
    public int FrameWidth { get; }
    public int FrameHeight { get; }

    /// <summary>Computes tile destination rects in <paramref name="boxW"/>×<paramref name="boxH"/> and source crop rects
    /// in <paramref name="picW"/>×<paramref name="picH"/>. Returns null when metadata is missing or invalid.</summary>
    public static NormalizedGridLayout? Compute(
        MonitorList? list,
        double boxW,
        double boxH,
        int picW,
        int picH,
        double gutter = DefaultGutter)
    {
        if (list is not { Selected: -1, FrameX: { } fx, FrameY: { } fy, FrameWidth: > 0 and var fw, FrameHeight: > 0 and var fh })
            return null;
        if (boxW <= 0 || boxH <= 0 || picW <= 0 || picH <= 0)
            return null;

        var valid = (list.Monitors ?? []).Where(m => m is { Width: > 0, Height: > 0 }).ToList();
        if (valid.Count <= 1)
            return null;

        var rows = GroupIntoRows(valid);
        var rowCount = rows.Count;
        var availH = Math.Max(1.0, boxH - (rowCount - 1) * gutter);
        var tileH = availH / rowCount;

        foreach (var row in rows)
        {
            var sumAspect = row.Sum(m => (double)m.Width / m.Height);
            var availW = Math.Max(1.0, boxW - (row.Count - 1) * gutter);
            tileH = Math.Min(tileH, availW / sumAspect);
        }
        if (tileH <= 0) return null;

        var totalH = rowCount * tileH + (rowCount - 1) * gutter;
        var startY = (boxH - totalH) / 2.0;

        var tiles = new List<NormalizedGridTile>(valid.Count);
        for (var r = 0; r < rowCount; r++)
        {
            var row = rows[r];
            var rowW = row.Sum(m => tileH * ((double)m.Width / m.Height)) + (row.Count - 1) * gutter;
            var curX = (boxW - rowW) / 2.0;
            var curY = startY + r * (tileH + gutter);

            foreach (var m in row)
            {
                var tileW = tileH * ((double)m.Width / m.Height);
                var dest = new GridRect(curX, curY, tileW, tileH);

                var srcX = (m.X - fx) * (double)picW / fw;
                var srcY = (m.Y - fy) * (double)picH / fh;
                var srcW = m.Width * (double)picW / fw;
                var srcH = m.Height * (double)picH / fh;
                var source = new GridRect(srcX, srcY, srcW, srcH);

                tiles.Add(new NormalizedGridTile(m, dest, source));
                curX += tileW + gutter;
            }
        }

        return new NormalizedGridLayout(tiles, fx, fy, fw, fh);
    }

    /// <summary>Groups monitors into visual rows by vertical overlap, ordered top-to-bottom and left-to-right.</summary>
    private static List<List<MonitorEntry>> GroupIntoRows(List<MonitorEntry> monitors)
    {
        var sorted = monitors.OrderBy(m => m.Y + m.Height / 2.0).ThenBy(m => m.X).ToList();
        var rows = new List<List<MonitorEntry>>();

        foreach (var m in sorted)
        {
            List<MonitorEntry>? targetRow = null;
            foreach (var row in rows)
            {
                var rowTop = row.Min(x => x.Y);
                var rowBottom = row.Max(x => x.Y + x.Height);
                var overlap = Math.Min(rowBottom, m.Y + m.Height) - Math.Max(rowTop, m.Y);
                var minH = Math.Min(rowBottom - rowTop, m.Height);
                if (overlap >= minH * 0.3)
                {
                    targetRow = row;
                    break;
                }
            }
            if (targetRow == null)
            {
                targetRow = [];
                rows.Add(targetRow);
            }
            targetRow.Add(m);
        }

        foreach (var row in rows)
            row.Sort((a, b) => a.X.CompareTo(b.X));

        rows.Sort((a, b) => a.Min(m => m.Y).CompareTo(b.Min(m => m.Y)));
        return rows;
    }

    /// <summary>Finds the tile under (<paramref name="px"/>, <paramref name="py"/>); null if in a gutter or outer letterbox.</summary>
    public NormalizedGridTile? HitTest(double px, double py)
    {
        foreach (var tile in Tiles)
        {
            if (tile.Dest.Contains(px, py)) return tile;
        }
        return null;
    }

    /// <summary>Maps a point inside a tile to exact virtual-desktop host coordinates, or null if outside all tiles.</summary>
    public (double HostX, double HostY, NormalizedGridTile Tile)? MapToHost(double px, double py)
    {
        var tile = HitTest(px, py);
        return tile == null ? null : MapToHost(px, py, tile);
    }

    /// <summary>Maps a point clamped to <paramref name="tile"/> to exact virtual-desktop host coordinates.</summary>
    public (double HostX, double HostY, NormalizedGridTile Tile) MapToHost(double px, double py, NormalizedGridTile tile)
    {
        var u = Math.Clamp((px - tile.Dest.X) / tile.Dest.Width, 0.0, 1.0);
        var v = Math.Clamp((py - tile.Dest.Y) / tile.Dest.Height, 0.0, 1.0);
        var hostX = tile.Monitor.X + u * tile.Monitor.Width;
        var hostY = tile.Monitor.Y + v * tile.Monitor.Height;
        return (hostX, hostY, tile);
    }

    /// <summary>Maps a point to normalized protocol coordinates (0..MaxCoordinate) over the combined frame, or null
    /// if the point falls in a gutter or outer letterbox.</summary>
    public (int X, int Y, NormalizedGridTile Tile)? ToPicture(double px, double py)
    {
        if (MapToHost(px, py) is not var (hostX, hostY, tile)) return null;
        var (nx, ny) = HostToProtocol(hostX, hostY);
        return (nx, ny, tile);
    }

    /// <summary>Maps a point clamped to <paramref name="tile"/> to normalized protocol coordinates (0..MaxCoordinate).</summary>
    public (int X, int Y) ToPictureClamped(double px, double py, NormalizedGridTile tile)
    {
        var (hostX, hostY, _) = MapToHost(px, py, tile);
        return HostToProtocol(hostX, hostY);
    }

    public (int X, int Y) HostToProtocol(double hostX, double hostY)
    {
        var nx = Math.Clamp((hostX - FrameX) / FrameWidth, 0.0, 1.0);
        var ny = Math.Clamp((hostY - FrameY) / FrameHeight, 0.0, 1.0);
        return ((int)Math.Round(nx * ScreenProtocol.MaxCoordinate),
                (int)Math.Round(ny * ScreenProtocol.MaxCoordinate));
    }
}
