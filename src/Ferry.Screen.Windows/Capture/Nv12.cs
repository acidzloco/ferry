namespace Ferry.Screen.Windows.Capture;

/// <summary>BGRA → NV12 (BT.709, limited range), the input format of the H.264 encoders.</summary>
public static class Nv12
{
    public static int Size(int w, int h) => w * h * 3 / 2;

    public static void FromBgra(ReadOnlySpan<byte> bgra, int w, int h, int stride, Span<byte> nv12)
    {
        var yPlane = nv12[..(w * h)];
        var uv = nv12[(w * h)..];
        for (var y = 0; y < h; y++)
        {
            var row = bgra.Slice(y * stride, w * 4);
            var yRow = yPlane.Slice(y * w, w);
            for (var x = 0; x < w; x++)
            {
                int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                yRow[x] = Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);
            }
        }
        for (var y = 0; y < h / 2; y++)
        {
            var r0 = bgra.Slice(y * 2 * stride, w * 4);
            var r1 = bgra.Slice((y * 2 + 1) * stride, w * 4);
            var uvRow = uv.Slice(y * w, w);
            for (var x = 0; x < w / 2; x++)
            {
                var i = x * 8;
                var b = (r0[i] + r0[i + 4] + r1[i] + r1[i + 4] + 2) >> 2;
                var g = (r0[i + 1] + r0[i + 5] + r1[i + 1] + r1[i + 5] + 2) >> 2;
                var r = (r0[i + 2] + r0[i + 6] + r1[i + 2] + r1[i + 6] + 2) >> 2;
                uvRow[x * 2] = Clamp(((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128);
                uvRow[x * 2 + 1] = Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128);
            }
        }
    }

    /// <summary>NV12 (BT.709 limited) → BGRA. <paramref name="stride"/> is the Y row pitch; the UV plane starts at
    /// stride * <paramref name="planeHeight"/> (decoders pad the height, e.g. 1088 for 1080).</summary>
    public static void ToBgra(ReadOnlySpan<byte> nv12, int w, int h, int stride, int planeHeight, Span<byte> bgra)
    {
        var uvBase = stride * planeHeight;
        for (var y = 0; y < h; y++)
        {
            var yRow = nv12.Slice(y * stride, w);
            var uvRow = nv12.Slice(uvBase + (y / 2) * stride, w);
            var o = bgra.Slice(y * w * 4, w * 4);
            for (var x = 0; x < w; x++)
            {
                var c = 298 * (yRow[x] - 16);
                var u = uvRow[x & ~1] - 128;
                var v = uvRow[(x & ~1) + 1] - 128;
                o[x * 4] = Clamp((c + 541 * u + 128) >> 8);
                o[x * 4 + 1] = Clamp((c - 55 * u - 136 * v + 128) >> 8);
                o[x * 4 + 2] = Clamp((c + 459 * v + 128) >> 8);
                o[x * 4 + 3] = 255;
            }
        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
