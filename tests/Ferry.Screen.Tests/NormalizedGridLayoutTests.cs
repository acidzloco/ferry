using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Capture;
using Ferry.Screen.Windows.Input;
using Xunit;

namespace Ferry.Screen.Tests;

public sealed class NormalizedGridLayoutTests
{
    private static MonitorList MixedFourMonitors()
    {
        // Mixed 4K + 2K + two 1080p, with negative left/top coordinates on secondary displays.
        // Row 1 (top): 1080p at (-1920, -1080) and 2K at (0, -1440)
        // Row 2 (bottom): 4K primary at (0, 0) and 1080p at (3840, 540)
        MonitorEntry[] entries =
        [
            new(0, "Monitor 1 — 3840×2160 (main)", 3840, 2160, true, 0, 0),
            new(1, "Monitor 2 — 2560×1440", 2560, 1440, false, 0, -1440),
            new(2, "Monitor 3 — 1920×1080", 1920, 1080, false, -1920, -1080),
            new(3, "Monitor 4 — 1920×1080", 1920, 1080, false, 3840, 540),
        ];
        return new MonitorList(entries, -1, true)
        {
            FrameX = -1920,
            FrameY = -1440,
            FrameWidth = 7680,  // -1920 .. 5760
            FrameHeight = 3600, // -1440 .. 2160
        };
    }

    [Fact]
    public void Normalizes_mixed_4k_2k_1080p_into_uniform_row_heights_preserving_aspect_ratios()
    {
        var list = MixedFourMonitors();
        var layout = NormalizedGridLayout.Compute(list, 1000, 600, 1920, 900);
        Assert.NotNull(layout);
        Assert.Equal(4, layout.Tiles.Count);

        var rowHeight = layout.Tiles[0].Dest.Height;
        Assert.True(rowHeight > 0);
        foreach (var tile in layout.Tiles)
        {
            Assert.Equal(rowHeight, tile.Dest.Height, 6);
            var expectedRatio = (double)tile.Monitor.Width / tile.Monitor.Height;
            Assert.Equal(expectedRatio, tile.Dest.Width / tile.Dest.Height, 4);
        }

        // Source crop rects map each monitor into the combined 1920x900 video frame.
        var m4k = layout.Tiles.Single(t => t.Monitor.Index == 0);
        Assert.Equal((0 - (-1920)) * 1920.0 / 7680.0, m4k.Source.X, 4);
        Assert.Equal((0 - (-1440)) * 900.0 / 3600.0, m4k.Source.Y, 4);
        Assert.Equal(3840 * 1920.0 / 7680.0, m4k.Source.Width, 4);
        Assert.Equal(2160 * 900.0 / 3600.0, m4k.Source.Height, 4);
    }

    [Fact]
    public void Rejects_gutters_and_outer_letterbox_areas()
    {
        var list = MixedFourMonitors();
        var layout = NormalizedGridLayout.Compute(list, 1000, 600, 1920, 900, gutter: 12);
        Assert.NotNull(layout);

        // Outer top-left corner (letterbox) -> null
        Assert.Null(layout.HitTest(0, 0));
        Assert.Null(layout.ToPicture(0, 0));

        // Gutter between two tiles in the same row -> null
        var topRow = layout.Tiles.Where(t => Math.Abs(t.Dest.Y - layout.Tiles[0].Dest.Y) < 1).OrderBy(t => t.Dest.X).ToList();
        Assert.True(topRow.Count >= 2);
        var gutterX = topRow[0].Dest.X + topRow[0].Dest.Width + 6;
        var gutterY = topRow[0].Dest.Y + topRow[0].Dest.Height / 2;
        Assert.Null(layout.HitTest(gutterX, gutterY));
        Assert.Null(layout.ToPicture(gutterX, gutterY));
    }

    [Fact]
    public void Clamps_drag_coordinates_to_tile_edges()
    {
        var list = MixedFourMonitors();
        var layout = NormalizedGridLayout.Compute(list, 1000, 600, 1920, 900);
        Assert.NotNull(layout);

        var tile = layout.Tiles.Single(t => t.Monitor.Index == 2); // (-1920, -1080) 1920x1080
        var topLeft = layout.MapToHost(tile.Dest.X - 50, tile.Dest.Y - 50, tile);
        Assert.Equal(-1920, topLeft.HostX, 3);
        Assert.Equal(-1080, topLeft.HostY, 3);

        var bottomRight = layout.MapToHost(tile.Dest.X + tile.Dest.Width + 50, tile.Dest.Y + tile.Dest.Height + 50, tile);
        Assert.Equal(0, bottomRight.HostX, 3);
        Assert.Equal(0, bottomRight.HostY, 3);
    }

    [Fact]
    public void Round_trip_pointer_mapping_is_accurate_across_4k_2k_and_1080p_tiles()
    {
        var list = MixedFourMonitors();
        var layout = NormalizedGridLayout.Compute(list, 1200, 700, 1920, 900);
        Assert.NotNull(layout);

        var virtualScreen = new OutputRect(layout.FrameX, layout.FrameY, layout.FrameWidth, layout.FrameHeight);
        foreach (var tile in layout.Tiles)
        {
            // Center of each tile should map to the exact center of that monitor on the host.
            var cx = tile.Dest.X + tile.Dest.Width / 2;
            var cy = tile.Dest.Y + tile.Dest.Height / 2;
            var mapped = layout.ToPicture(cx, cy);
            Assert.NotNull(mapped);
            Assert.Equal(tile.Monitor.Index, mapped.Value.Tile.Monitor.Index);

            var (absX, absY) = PointerMath.ToAbsolute(mapped.Value.X, mapped.Value.Y, virtualScreen, virtualScreen);
            var expectedAbsX = (int)Math.Round(((tile.Monitor.X + tile.Monitor.Width / 2.0) - virtualScreen.X) * ScreenProtocol.MaxCoordinate / (virtualScreen.Width - 1));
            var expectedAbsY = (int)Math.Round(((tile.Monitor.Y + tile.Monitor.Height / 2.0) - virtualScreen.Y) * ScreenProtocol.MaxCoordinate / (virtualScreen.Height - 1));
            Assert.InRange(Math.Abs(absX - expectedAbsX), 0, 20);
            Assert.InRange(Math.Abs(absY - expectedAbsY), 0, 20);
        }
    }

    [Fact]
    public void Falls_back_gracefully_when_older_host_omits_bounds_metadata()
    {
        var legacy = new MonitorList(
        [
            new MonitorEntry(0, "Monitor 1", 1920, 1080, true),
            new MonitorEntry(1, "Monitor 2", 2560, 1440, false),
        ], -1, true);

        Assert.Null(NormalizedGridLayout.Compute(legacy, 1000, 600, 1920, 1080));
    }
}
