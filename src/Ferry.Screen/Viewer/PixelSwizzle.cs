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
}
