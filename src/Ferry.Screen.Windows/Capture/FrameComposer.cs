namespace Ferry.Screen.Windows.Capture;

/// <summary>CPU copies of BGRA pixels into the shared picture: turns rotated monitors upright and resamples
/// (bilinear, used for ratios between 1 and 2 after the GPU's halving).</summary>
public static class FrameComposer
{
    /// <param name="src">Native (as the GPU holds it) BGRA image, srcW x srcH.</param>
    /// <param name="dx">Where the upright image's top-left goes in <paramref name="dst"/>.</param>
    /// <param name="outW">Upright size to draw at; pixels outside <paramref name="dst"/> are clipped.</param>
    public static void Blit(ReadOnlySpan<byte> src, int srcW, int srcH, int srcStride,
        Span<byte> dst, int dstW, int dstH, int dstStride, int dx, int dy, int outW, int outH, ScreenRotation rotation)
    {
        var turned = rotation is ScreenRotation.Rotate90 or ScreenRotation.Rotate270;
        var (uw, uh) = turned ? (srcH, srcW) : (srcW, srcH);
        var x0 = Math.Max(0, -dx);
        var y0 = Math.Max(0, -dy);
        var x1 = Math.Min(outW, dstW - dx);
        var y1 = Math.Min(outH, dstH - dy);
        if (x0 >= x1 || y0 >= y1) return;

        if (rotation == ScreenRotation.Identity && uw == outW && uh == outH)
        {
            var bytes = (x1 - x0) * 4;
            for (var y = y0; y < y1; y++)
                src.Slice(y * srcStride + x0 * 4, bytes).CopyTo(dst.Slice((dy + y) * dstStride + (dx + x0) * 4, bytes));
            return;
        }

        // Fixed point (16.16) source position of each output pixel centre, in upright coordinates.
        var stepX = ((long)uw << 16) / outW;
        var stepY = ((long)uh << 16) / outH;
        for (var oy = y0; oy < y1; oy++)
        {
            var fy = Math.Clamp(((2L * oy + 1) * stepY >> 1) - 0x8000, 0, ((long)uh - 1) << 16);
            var vy0 = (int)(fy >> 16);
            var vy1 = Math.Min(vy0 + 1, uh - 1);
            var wy = (int)(fy & 0xFFFF) >> 8;
            var row = dst.Slice((dy + oy) * dstStride);
            for (var ox = x0; ox < x1; ox++)
            {
                var fx = Math.Clamp(((2L * ox + 1) * stepX >> 1) - 0x8000, 0, ((long)uw - 1) << 16);
                var ux0 = (int)(fx >> 16);
                var ux1 = Math.Min(ux0 + 1, uw - 1);
                var wx = (int)(fx & 0xFFFF) >> 8;
                var a = Offset(ux0, vy0); var b = Offset(ux1, vy0);
                var c = Offset(ux0, vy1); var d = Offset(ux1, vy1);
                var o = (dx + ox) * 4;
                for (var i = 0; i < 4; i++)
                {
                    var top = src[a + i] * (256 - wx) + src[b + i] * wx;
                    var bottom = src[c + i] * (256 - wx) + src[d + i] * wx;
                    row[o + i] = (byte)((top * (256 - wy) + bottom * wy + 32768) >> 16);
                }
            }
        }

        int Offset(int ux, int uy)
        {
            var (nx, ny) = rotation switch
            {
                ScreenRotation.Rotate90 => (uy, srcH - 1 - ux),
                ScreenRotation.Rotate180 => (srcW - 1 - ux, srcH - 1 - uy),
                ScreenRotation.Rotate270 => (srcW - 1 - uy, ux),
                _ => (ux, uy),
            };
            return ny * srcStride + nx * 4;
        }
    }
}
