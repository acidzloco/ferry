using Ferry.Screen.Host;
using Ferry.Screen.Windows.Capture;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests;

public class CaptureLayoutTests
{
    [Theory]
    [InlineData(3840, 2160, 1, 1920, 1080)]
    [InlineData(1920, 1080, 0, 1920, 1080)]
    [InlineData(2560, 1440, 0, 1920, 1080)] // exact 0.75 scale, not a 1280x720 halving
    [InlineData(5120, 1440, 1, 1920, 540)]
    [InlineData(1366, 768, 0, 1366, 768)]
    [InlineData(1080, 1920, 0, 1080, 1920)] // portrait: long edge exactly 1920
    public void Single_monitor_keeps_aspect_with_the_long_edge_within_the_limit(int w, int h, int level, int ow, int oh)
    {
        var l = CaptureLayout.Compute([new OutputRect(0, 0, w, h)], 1920, 1920);
        Assert.Equal(level, l.Level);
        Assert.Equal((ow, oh), (l.Width, l.Height));
    }

    [Fact]
    public void Two_monitors_with_one_at_negative_x_are_placed_by_desktop_position()
    {
        var l = CaptureLayout.Compute([new OutputRect(0, 0, 3840, 2160), new OutputRect(-1920, 0, 1920, 1080)], 1920, 1920);
        Assert.Equal(1, l.Level); // 5760 wide -> scale 1/3: GPU halves once, the CPU does the rest
        Assert.Equal((1920, 720), (l.Width, l.Height));
        Assert.Equal(new Placement(640, 0, 1280, 720), l.Placements[0]);
        Assert.Equal(new Placement(0, 0, 640, 360), l.Placements[1]);
    }

    [Fact]
    public void Odd_sizes_are_made_even_for_the_encoder()
    {
        var l = CaptureLayout.Compute([new OutputRect(0, 0, 1365, 767)], 1920, 1920);
        Assert.Equal((1364, 766), (l.Width, l.Height));
    }

    [Fact]
    public void Fits_inside_a_fixed_canvas()
    {
        var l = CaptureLayout.Compute([new OutputRect(0, 0, 3840, 2160)], 1280, 720);
        Assert.Equal((1280, 720), (l.Width, l.Height));
        Assert.Equal(1, l.Level);
    }
}

public class FrameComposerTests
{
    private static byte[] Image(int w, int h, Func<int, int, byte> value)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                b[(y * w + x) * 4] = value(x, y);
        return b;
    }

    /// <summary>A large picture is shrunk by four at once: a smooth slope must stay smooth, also where the parts meet.</summary>
    [Theory]
    [InlineData(ScreenRotation.Identity)]
    [InlineData(ScreenRotation.Rotate180)]
    public void A_large_picture_is_shrunk_without_seams(ScreenRotation rotation)
    {
        const int w = 1280, h = 1000, ow = 960, oh = 750;
        var src = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                (src[(y * w + x) * 4], src[(y * w + x) * 4 + 1], src[(y * w + x) * 4 + 2], src[(y * w + x) * 4 + 3]) =
                    ((byte)(y * 250 / h), (byte)(x * 250 / w), 77, 255);
        var dst = new byte[ow * oh * 4];
        FrameComposer.Blit(src, w, h, w * 4, dst, ow, oh, ow * 4, 0, 0, ow, oh, rotation);
        for (var y = 0; y < oh; y++)
            for (var x = 0; x < ow; x++)
            {
                var o = (y * ow + x) * 4;
                var (ey, ex) = rotation == ScreenRotation.Identity ? (y, x) : (oh - 1 - y, ow - 1 - x);
                if (Math.Abs(dst[o] - ey * 250.0 / oh) > 1.5 || Math.Abs(dst[o + 1] - ex * 250.0 / ow) > 1.5 || dst[o + 2] != 77 || dst[o + 3] != 255)
                    Assert.Fail($"pixel {x},{y}: {dst[o]} {dst[o + 1]} {dst[o + 2]} {dst[o + 3]}");
            }
    }

    [Fact]
    public void Blit_places_and_clips()
    {
        var src = Image(4, 2, (x, y) => (byte)(10 + y * 4 + x));
        var dst = new byte[6 * 3 * 4];
        FrameComposer.Blit(src, 4, 2, 16, dst, 6, 3, 6 * 4, 3, 2, 4, 2, ScreenRotation.Identity);
        Assert.Equal(10, dst[(2 * 6 + 3) * 4]);
        Assert.Equal(12, dst[(2 * 6 + 5) * 4]); // x=2 of src lands on the last column; x=3 is clipped
        Assert.Equal(0, dst[(1 * 6 + 3) * 4]);
    }

    [Theory]
    [InlineData(ScreenRotation.Rotate90)]
    [InlineData(ScreenRotation.Rotate180)]
    [InlineData(ScreenRotation.Rotate270)]
    public void Rotated_monitors_are_turned_upright(ScreenRotation rotation)
    {
        // Native (unrotated) 3x2 image; upright result is 2x3 for 90/270, 3x2 for 180.
        var src = Image(3, 2, (x, y) => (byte)(1 + y * 3 + x));
        var (w, h) = rotation == ScreenRotation.Rotate180 ? (3, 2) : (2, 3);
        var dst = new byte[w * h * 4];
        FrameComposer.Blit(src, 3, 2, 12, dst, w, h, w * 4, 0, 0, w, h, rotation);
        byte At(int x, int y) => dst[(y * w + x) * 4];
        switch (rotation)
        {
            case ScreenRotation.Rotate90:  // clockwise: top-left upright = native bottom-left
                Assert.Equal(new byte[] { 4, 1, 5, 2, 6, 3 }, new[] { At(0, 0), At(1, 0), At(0, 1), At(1, 1), At(0, 2), At(1, 2) });
                break;
            case ScreenRotation.Rotate180:
                Assert.Equal(new byte[] { 6, 5, 4, 3, 2, 1 }, new[] { At(0, 0), At(1, 0), At(2, 0), At(0, 1), At(1, 1), At(2, 1) });
                break;
            case ScreenRotation.Rotate270:
                Assert.Equal(new byte[] { 3, 6, 2, 5, 1, 4 }, new[] { At(0, 0), At(1, 0), At(0, 1), At(1, 1), At(0, 2), At(1, 2) });
                break;
        }
    }

    [Fact]
    public void Halving_averages_each_two_by_two_block()
    {
        var src = Image(4, 2, (x, y) => (byte)(x * 40 + y * 100)); // row0: 0,40,80,120  row1: 100,140,180,220
        var dst = new byte[2 * 1 * 4];
        FrameComposer.Blit(src, 4, 2, 16, dst, 2, 1, 8, 0, 0, 2, 1, ScreenRotation.Identity);
        Assert.InRange(dst[0], 69, 71);   // (0+40+100+140)/4
        Assert.InRange(dst[4], 149, 151); // (80+120+180+220)/4
    }

    [Fact]
    public void Scaling_a_flat_colour_keeps_it_and_fills_the_whole_placement()
    {
        var src = Image(7, 5, (_, _) => 77);
        var dst = new byte[10 * 10 * 4];
        FrameComposer.Blit(src, 7, 5, 28, dst, 10, 10, 40, 1, 1, 5, 4, ScreenRotation.Identity);
        for (var y = 0; y < 10; y++)
            for (var x = 0; x < 10; x++)
                Assert.Equal(x is >= 1 and < 6 && y is >= 1 and < 5 ? 77 : 0, dst[(y * 10 + x) * 4]);
    }
}

public class CursorBlenderTests
{
    private static byte[] Canvas(int w, int h, byte b, byte g, byte r)
    {
        var c = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) { c[i * 4] = b; c[i * 4 + 1] = g; c[i * 4 + 2] = r; c[i * 4 + 3] = 255; }
        return c;
    }

    [Fact]
    public void Color_cursor_blends_with_alpha_and_clips_at_edges()
    {
        var canvas = Canvas(4, 4, 0, 0, 0);
        // 2x2 colour cursor: opaque white, half-transparent white, transparent, opaque red
        var shape = new PointerShape(PointerShapeType.Color, 2, 2, 8, 0, 0,
            [255, 255, 255, 255, 255, 255, 255, 128, 9, 9, 9, 0, 0, 0, 255, 255]);
        CursorBlender.Blend(canvas, 4, 4, 16, 3, 3, shape, scale: 1);
        Assert.Equal(255, canvas[(3 * 4 + 3) * 4]); // only the top-left pixel is on the canvas
        Assert.Equal(0, canvas[(2 * 4 + 3) * 4]);   // nothing else touched
        CursorBlender.Blend(canvas, 4, 4, 16, 0, 0, shape, scale: 1);
        Assert.InRange(canvas[(0 * 4 + 1) * 4], 126, 130); // half alpha over black
        Assert.Equal(0, canvas[(1 * 4 + 0) * 4]);           // transparent
        Assert.Equal(255, canvas[(1 * 4 + 1) * 4 + 2]);     // red
    }

    [Fact]
    public void Monochrome_cursor_follows_and_xor_masks()
    {
        var canvas = Canvas(2, 1, 10, 20, 30);
        // 2x1 monochrome: AND row then XOR row, 1 bit per pixel, pitch 1. Pixel 0: AND=0,XOR=1 -> white; pixel 1: AND=1,XOR=1 -> invert.
        var shape = new PointerShape(PointerShapeType.Monochrome, 2, 2, 1, 0, 0, [0b0100_0000, 0b1100_0000]);
        CursorBlender.Blend(canvas, 2, 1, 8, 0, 0, shape, scale: 1);
        Assert.Equal(new byte[] { 255, 255, 255 }, canvas[0..3]);
        Assert.Equal(new byte[] { 245, 235, 225 }, canvas[4..7]);
    }

    [Fact]
    public void Cursor_shrinks_with_the_picture()
    {
        var canvas = Canvas(4, 4, 0, 0, 0);
        var data = new byte[4 * 4 * 4];
        for (var i = 0; i < 16; i++) { data[i * 4] = data[i * 4 + 1] = data[i * 4 + 2] = data[i * 4 + 3] = 255; }
        CursorBlender.Blend(canvas, 4, 4, 16, 0, 0, new PointerShape(PointerShapeType.Color, 4, 4, 16, 0, 0, data), scale: 0.5);
        Assert.Equal(255, canvas[(1 * 4 + 1) * 4]);
        Assert.Equal(0, canvas[(2 * 4 + 2) * 4]); // 4x4 cursor drawn as 2x2
    }
}

public class Nv12Tests
{
    [Theory]
    [InlineData(255, 0, 0, 63, 102, 240)]
    [InlineData(0, 255, 0, 173, 42, 26)]
    [InlineData(0, 0, 255, 32, 240, 118)]
    [InlineData(255, 255, 255, 235, 128, 128)]
    [InlineData(0, 0, 0, 16, 128, 128)]
    public void Solid_colours_match_bt709_limited_range(byte r, byte g, byte b, int y, int u, int v)
    {
        const int w = 4, h = 2;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) { bgra[i * 4] = b; bgra[i * 4 + 1] = g; bgra[i * 4 + 2] = r; bgra[i * 4 + 3] = 255; }
        var nv12 = new byte[w * h * 3 / 2];
        Nv12.FromBgra(bgra, w, h, w * 4, nv12);
        Assert.All(nv12[..(w * h)], px => Assert.InRange(px, y - 2, y + 2));
        for (var i = w * h; i < nv12.Length; i += 2)
        {
            Assert.InRange(nv12[i], u - 2, u + 2);
            Assert.InRange(nv12[i + 1], v - 2, v + 2);
        }
    }
}

public class CaptureErrorsTests
{
    [Theory]
    [InlineData(unchecked((int)0x887A0026), true)]  // DXGI_ERROR_ACCESS_LOST
    [InlineData(unchecked((int)0x887A0028), true)]  // DXGI_ERROR_SESSION_DISCONNECTED
    [InlineData(unchecked((int)0x887A0005), true)]  // DXGI_ERROR_DEVICE_REMOVED
    [InlineData(unchecked((int)0x887A0007), true)]  // DXGI_ERROR_DEVICE_RESET
    [InlineData(unchecked((int)0x80070005), true)]  // E_ACCESSDENIED (secure desktop)
    [InlineData(unchecked((int)0x887A002B), true)]  // DXGI_ERROR_ACCESS_DENIED
    [InlineData(unchecked((int)0x887A0004), true)]  // DXGI_ERROR_UNSUPPORTED
    [InlineData(unchecked((int)0x887A0027), false)] // DXGI_ERROR_WAIT_TIMEOUT is not a loss
    [InlineData(unchecked((int)0x80070057), false)] // E_INVALIDARG is a bug, not a loss
    public void Classifies_lost_capture(int hr, bool lost) => Assert.Equal(lost, CaptureErrors.IsLost(hr));
}

public class DesktopDuplicationCaptureTests
{
    private sealed class FakeSet(int index, int failAcquires) : IDuplicationSet
    {
        public CaptureLayout Layout { get; } = CaptureLayout.Compute([new OutputRect(0, 0, index == 0 ? 1920 : 3840, index == 0 ? 1080 : 2160)], 1920, 1080);
        public bool Disposed;
        public bool FailNext;
        /// <summary>False = Windows has no new picture (nothing changed, or the desktop isn't being drawn).</summary>
        public bool Deliver = true;
        private int _calls;

        public bool Acquire(Span<byte> canvas, int canvasW, int canvasH, int stride, int offX, int offY, int timeoutMs, PointerState pointer)
        {
            if (_calls++ < failAcquires) throw new CaptureLostException("screen locked");
            if (FailNext) { FailNext = false; throw new CaptureLostException("screen locked"); }
            if (!Deliver) return false;
            for (var y = 0; y < Layout.Height; y++)
                canvas.Slice((y + offY) * stride + offX * 4, Layout.Width * 4).Fill((byte)(100 + index));
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Access_lost_recovers_and_reports_unavailable_once()
    {
        var time = new FakeTimeProvider();
        var sets = new List<FakeSet>();
        var capture = new DesktopDuplicationCapture(ScreenScope.AllMonitors, 1920, (_, _, _) =>
        {
            var s = new FakeSet(0, sets.Count is 1 or 2 ? 1 : 0); // sets 2 and 3 are still locked
            sets.Add(s);
            return s;
        }, time);
        var unavailable = new List<string>();
        capture.Unavailable += unavailable.Add;
        Assert.Equal((1920, 1080), (capture.Width, capture.Height));

        Assert.NotNull(capture.Next(TimeSpan.Zero));
        sets[0].FailNext = true;
        Assert.Null(capture.Next(TimeSpan.Zero)); // lost
        Assert.True(sets[0].Disposed);
        Assert.Null(capture.Next(TimeSpan.Zero)); // waiting for the retry
        time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Null(capture.Next(TimeSpan.Zero)); // new set, still locked (1st failure)
        time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Null(capture.Next(TimeSpan.Zero)); // new set, still locked (2nd failure)
        time.Advance(TimeSpan.FromSeconds(1.1));
        var frame = capture.Next(TimeSpan.Zero);
        Assert.NotNull(frame);
        Assert.Equal(100, frame.Bgra.Span[0]);
        Assert.Single(unavailable);
        Assert.True(capture.Available);
    }

    [Fact]
    public void A_resolution_change_keeps_the_canvas_size_and_centres_the_new_picture()
    {
        var time = new FakeTimeProvider();
        var n = 0;
        var capture = new DesktopDuplicationCapture(ScreenScope.AllMonitors, 1920, (_, maxW, maxH) =>
        {
            var s = new FakeSet(n == 0 ? 0 : 1, 0);
            Assert.True(n == 0 || (maxW == 1920 && maxH == 1080));
            n++;
            return s;
        }, time);
        Assert.NotNull(capture.Next(TimeSpan.Zero));
        capture.Lose("display settings changed");
        time.Advance(TimeSpan.FromSeconds(1.1));
        var f = capture.Next(TimeSpan.Zero)!;
        Assert.Equal((1920, 1080), (f.Width, f.Height));
        Assert.Equal(101, f.Bgra.Span[0]); // the 4K desktop at level 1 fills 1920x1080 exactly
    }

    [Fact]
    public void A_rebuilt_capture_shows_nothing_until_windows_gives_a_real_picture()
    {
        // Win+L: capture is lost, rebuilt while the lock screen shows, and Windows draws no desktop frames.
        var time = new FakeTimeProvider();
        var sets = new List<FakeSet>();
        var capture = new DesktopDuplicationCapture(ScreenScope.AllMonitors, 1920, (_, _, _) =>
        {
            var s = new FakeSet(0, 0) { Deliver = sets.Count == 0 };
            sets.Add(s);
            return s;
        }, time);
        Assert.NotNull(capture.Next(TimeSpan.Zero));
        sets[0].FailNext = true;
        Assert.Null(capture.Next(TimeSpan.Zero)); // lost
        time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Null(capture.Next(TimeSpan.Zero)); // rebuilt, but no picture yet: not a black frame
        Assert.Null(capture.Next(TimeSpan.Zero));
        Assert.False(capture.Available);

        sets[1].Deliver = true; // unlocked
        var f = capture.Next(TimeSpan.Zero);
        Assert.NotNull(f);
        Assert.Equal(100, f.Bgra.Span[0]);
        Assert.True(capture.Available);

        sets[1].Deliver = false; // a still desktop: the last picture stays
        Assert.Equal(100, capture.Next(TimeSpan.Zero)!.Bgra.Span[0]);
    }

    [Fact]
    public void Not_on_the_user_desktop_means_unavailable_until_back()
    {
        var time = new FakeTimeProvider();
        var onDesktop = true;
        var sets = new List<FakeSet>();
        var capture = new DesktopDuplicationCapture(ScreenScope.AllMonitors, 1920, (_, _, _) =>
        {
            var s = new FakeSet(0, 0);
            sets.Add(s);
            return s;
        }, time, () => onDesktop);
        var unavailable = new List<string>();
        capture.Unavailable += unavailable.Add;
        Assert.NotNull(capture.Next(TimeSpan.Zero));

        onDesktop = false; // lock screen / sign-in / UAC: even if Windows still hands out frames
        for (var i = 0; i < 5; i++) { Assert.Null(capture.Next(TimeSpan.Zero)); time.Advance(TimeSpan.FromSeconds(2)); }
        Assert.Single(unavailable);
        Assert.True(sets[0].Disposed);
        Assert.Single(sets); // no rebuilding while the user's desktop isn't showing

        onDesktop = true;
        Assert.NotNull(capture.Next(TimeSpan.Zero)); // back at once, no extra wait
        Assert.True(capture.Available);
    }
}
