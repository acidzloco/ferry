using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Capture;

namespace Ferry.Screen.Tests;

/// <summary>The phone's decoder output (YUV_420_888 planes) must become exactly the picture the PC shows.</summary>
public class Yuv420Tests
{
    private static byte[] Pattern(int w, int h)
    {
        var bgra = new byte[w * h * 4];
        var rnd = new Random(7);
        rnd.NextBytes(bgra);
        for (var i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
        return bgra;
    }

    [Theory]
    [InlineData(64, 48)]
    [InlineData(38, 22)] // not a multiple of 16
    public void Semi_planar_planes_match_the_pc_conversion(int w, int h)
    {
        var nv12 = new byte[w * h * 3 / 2];
        Nv12.FromBgra(Pattern(w, h), w, h, w * 4, nv12);
        var pc = new byte[w * h * 4];
        Nv12.ToBgra(nv12, w, h, w, h, pc);

        var phone = new byte[w * h * 4];
        var uv = nv12.AsSpan(w * h);
        PixelSwizzle.Yuv420ToBgra(nv12.AsSpan(0, w * h), w, uv, uv[1..], w, 2, phone, w, h);
        Assert.Equal(pc, phone);
    }

    [Fact]
    public void Planar_planes_with_padded_strides_match_too()
    {
        const int w = 40, h = 30, yStride = 64, cStride = 32;
        var nv12 = new byte[w * h * 3 / 2];
        Nv12.FromBgra(Pattern(w, h), w, h, w * 4, nv12);
        var pc = new byte[w * h * 4];
        Nv12.ToBgra(nv12, w, h, w, h, pc);

        // The same picture as I420 with padded rows (how some phones lay out YUV_420_888).
        var y = new byte[yStride * h];
        var u = new byte[cStride * (h / 2)];
        var v = new byte[cStride * (h / 2)];
        for (var r = 0; r < h; r++) nv12.AsSpan(r * w, w).CopyTo(y.AsSpan(r * yStride));
        for (var r = 0; r < h / 2; r++)
            for (var c = 0; c < w / 2; c++)
            {
                u[r * cStride + c] = nv12[w * h + r * w + c * 2];
                v[r * cStride + c] = nv12[w * h + r * w + c * 2 + 1];
            }
        var phone = new byte[w * h * 4];
        PixelSwizzle.Yuv420ToBgra(y, yStride, u, v, cStride, 1, phone, w, h);
        Assert.Equal(pc, phone);
    }
}
