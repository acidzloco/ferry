using System.Runtime.Intrinsics;

namespace Ferry.Screen.Viewer;

/// <summary>RGBA rows (a platform decoder's output) into the BGRA pictures the viewer shows.</summary>
public static class PixelSwizzle
{
    private static readonly Vector128<byte> Order = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);

    /// <summary>Destination stride is width × 4.</summary>
    public static void RgbaToBgra(ReadOnlySpan<byte> src, int srcStride, Span<byte> dst, int width, int height)
    {
        var row = width * 4;
        if (srcStride < row) throw new ArgumentOutOfRangeException(nameof(srcStride));
        if (dst.Length < row * height || src.Length < srcStride * (height - 1) + row) throw new ArgumentException("Buffer too small.");
        for (var y = 0; y < height; y++)
        {
            var s = src.Slice(y * srcStride, row);
            var d = dst.Slice(y * row, row);
            var x = 0;
            if (Vector128.IsHardwareAccelerated)
                for (; x + 16 <= row; x += 16)
                    Vector128.Shuffle(Vector128.Create(s.Slice(x, 16)), Order).CopyTo(d.Slice(x, 16));
            for (; x < row; x += 4)
            {
                d[x] = s[x + 2];
                d[x + 1] = s[x + 1];
                d[x + 2] = s[x];
                d[x + 3] = s[x + 3];
            }
        }
    }

    /// <summary>
    /// A decoder's YUV 4:2:0 planes (Android YUV_420_888: any row stride, chroma pixel stride 1 = planar or 2 =
    /// semi-planar) into BGRA, with the PC's BT.709 limited-range integer maths so the phone shows the same colours.
    /// Destination stride is width × 4.
    /// </summary>
    public static void Yuv420ToBgra(ReadOnlySpan<byte> y, int yRowStride, ReadOnlySpan<byte> u, ReadOnlySpan<byte> v,
        int uvRowStride, int uvPixelStride, Span<byte> dst, int width, int height)
    {
        if (dst.Length < width * height * 4) throw new ArgumentException("Buffer too small.", nameof(dst));
        var cw = (width + 1) / 2;
        var needUv = uvRowStride * ((height + 1) / 2 - 1) + (cw - 1) * uvPixelStride + 1;
        if (y.Length < yRowStride * (height - 1) + width || u.Length < needUv || v.Length < needUv)
            throw new ArgumentException("Plane too small.");
        for (var row = 0; row < height; row++)
        {
            var yRow = y.Slice(row * yRowStride, width);
            var uRow = u[((row / 2) * uvRowStride)..];
            var vRow = v[((row / 2) * uvRowStride)..];
            var o = dst.Slice(row * width * 4, width * 4);
            for (var x = 0; x < width; x++)
            {
                var c = 298 * (yRow[x] - 16);
                var ci = (x >> 1) * uvPixelStride;
                var cu = uRow[ci] - 128;
                var cv = vRow[ci] - 128;
                o[x * 4] = Clamp((c + 541 * cu + 128) >> 8);
                o[x * 4 + 1] = Clamp((c - 55 * cu - 136 * cv + 128) >> 8);
                o[x * 4 + 2] = Clamp((c + 459 * cv + 128) >> 8);
                o[x * 4 + 3] = 255;
            }
        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
