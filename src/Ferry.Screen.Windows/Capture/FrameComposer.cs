using System.Runtime.Intrinsics;

namespace Ferry.Screen.Windows.Capture;

/// <summary>CPU copies of BGRA pixels into the shared picture: turns rotated monitors upright and resamples
/// (bilinear, used for ratios between 1 and 2 after the GPU's halving).</summary>
public static unsafe class FrameComposer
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
        // How far one step right and one step down in the upright picture move in the native one.
        var (origin, right, down) = rotation switch
        {
            ScreenRotation.Rotate90 => ((srcH - 1) * srcStride, -srcStride, 4),
            ScreenRotation.Rotate180 => ((srcH - 1) * srcStride + (srcW - 1) * 4, -4, -srcStride),
            ScreenRotation.Rotate270 => ((srcW - 1) * 4, srcStride, -4),
            _ => (0, 4, srcStride),
        };
        if (src.Length < (long)srcStride * (srcH - 1) + srcW * 4L || dst.Length < (long)(dy + y1 - 1) * dstStride + (dx + x1) * 4L)
            throw new ArgumentException("Buffer too small.");
        var at = new int[x1 - x0]; // for each output column: its left source pixel, and how much of the next one
        var next = new int[x1 - x0];
        var weight = new int[x1 - x0];
        for (var ox = x0; ox < x1; ox++)
        {
            var fx = Math.Clamp(((2L * ox + 1) * stepX >> 1) - 0x8000, 0, ((long)uw - 1) << 16);
            var ux = (int)(fx >> 16);
            (at[ox - x0], next[ox - x0], weight[ox - x0]) = (ux * right, Math.Min(ux + 1, uw - 1) * right, (int)(fx & 0xFFFF) >> 8);
        }
        fixed (byte* ps = src, pd = dst)
        {
            var (from, to) = ((nint)ps + origin, (nint)pd + (nint)(dx + x0) * 4);
            // On one core a 2560 wide screen took longer than a 60 fps picture may: large ones are split between four.
            var bands = (long)(x1 - x0) * (y1 - y0) >= 300_000 ? Math.Min(4, Environment.ProcessorCount) : 1;
            void Band(int b)
            {
                for (var oy = y0 + (y1 - y0) * b / bands; oy < y0 + (y1 - y0) * (b + 1) / bands; oy++)
                {
                    var fy = Math.Clamp(((2L * oy + 1) * stepY >> 1) - 0x8000, 0, ((long)uh - 1) << 16);
                    var uy = (int)(fy >> 16);
                    Row((byte*)from + (nint)uy * down, (byte*)from + (nint)Math.Min(uy + 1, uh - 1) * down, (int)(fy & 0xFFFF) >> 8,
                        (uint*)((byte*)to + (nint)(dy + oy) * dstStride), at, next, weight);
                }
            }
            if (bands == 1) Band(0);
            else Parallel.For(0, bands, Band);
        }
    }

    /// <summary>One output row between two source rows; the four colours of a pixel at once.</summary>
    private static void Row(byte* upper, byte* lower, int wy, uint* to, int[] at, int[] next, int[] weight)
    {
        var (w0, w1) = (Vector128.Create(256 - wy), Vector128.Create(wy));
        var half = Vector128.Create(32768);
        for (var x = 0; x < at.Length; x++)
        {
            var (a, b) = (at[x], next[x]);
            var wb = Vector128.Create(weight[x]);
            var wa = Vector128.Create(256) - wb;
            var top = Pixel(upper + a) * wa + Pixel(upper + b) * wb;
            var bottom = Pixel(lower + a) * wa + Pixel(lower + b) * wb;
            var mixed = ((top * w0 + bottom * w1 + half) >>> 16).AsUInt16();
            to[x] = Vector128.Narrow(Vector128.Narrow(mixed.AsUInt32(), mixed.AsUInt32()), Vector128<ushort>.Zero).AsUInt32().ToScalar();
        }
    }

    private static Vector128<int> Pixel(byte* p) =>
        Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(p)).AsByte())).AsInt32();
}
