using System.Diagnostics;
using Ferry.Screen.Windows.Capture;

namespace Ferry.Screen.Tests;

public class Nv12SpeedTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static void Plain(byte[] nv12, int w, int h, int stride, int planeHeight, byte[] bgra)
    {
        static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var uv = stride * planeHeight + y / 2 * stride + (x & ~1);
                int c = 298 * (nv12[y * stride + x] - 16), u = nv12[uv] - 128, v = nv12[uv + 1] - 128, o = (y * w + x) * 4;
                bgra[o] = Clamp((c + 541 * u + 128) >> 8);
                bgra[o + 1] = Clamp((c - 55 * u - 136 * v + 128) >> 8);
                bgra[o + 2] = Clamp((c + 459 * v + 128) >> 8);
                bgra[o + 3] = 255;
            }
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1088)]
    [InlineData(1118, 2450, 1120, 2464)] // a phone: not a multiple of eight, padded rows
    [InlineData(6, 4, 16, 4)]            // narrower than one step
    public void The_fast_colours_are_the_same_to_the_last_bit(int w, int h, int stride, int planeHeight)
    {
        var nv12 = new byte[stride * planeHeight * 3 / 2];
        new Random(7).NextBytes(nv12); // every value, also those no camera or encoder makes
        byte[] want = new byte[w * h * 4], got = new byte[w * h * 4];
        Plain(nv12, w, h, stride, planeHeight, want);
        Nv12.ToBgra(nv12, w, h, stride, planeHeight, got);
        Assert.True(want.AsSpan().SequenceEqual(got));
        if (w < 100) return;
        for (var i = 0; i < 60; i++) Nv12.ToBgra(nv12, w, h, stride, planeHeight, got);
        double Ms(Action a) { var t = Stopwatch.GetTimestamp(); for (var i = 0; i < 20; i++) a(); return Stopwatch.GetElapsedTime(t).TotalMilliseconds / 20; }
        output.WriteLine($"{w}x{h}: plain {Ms(() => Plain(nv12, w, h, stride, planeHeight, want)):F2} ms, now {Ms(() => Nv12.ToBgra(nv12, w, h, stride, planeHeight, got)):F2} ms");
    }

    [Theory]
    [InlineData(3840, 2160)]
    [InlineData(1118, 2450)]
    [InlineData(6, 4)]
    public void The_fast_way_into_the_encoder_is_the_same_to_the_last_bit(int w, int h)
    {
        static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
        var bgra = new byte[w * h * 4];
        new Random(11).NextBytes(bgra);
        for (var i = 0; i < Math.Min(64, bgra.Length); i++) bgra[i] = (byte)(i % 8 < 4 ? 0 : 255); // the ends of the scale
        byte[] want = new byte[Nv12.Size(w, h)], got = new byte[Nv12.Size(w, h)];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                want[y * w + x] = Clamp(((47 * bgra[i + 2] + 157 * bgra[i + 1] + 16 * bgra[i] + 128) >> 8) + 16);
            }
        for (var y = 0; y < h / 2; y++)
            for (var x = 0; x < w / 2; x++)
            {
                int Sum(int c) => (bgra[(y * 2 * w + x * 2) * 4 + c] + bgra[(y * 2 * w + x * 2 + 1) * 4 + c]
                    + bgra[((y * 2 + 1) * w + x * 2) * 4 + c] + bgra[((y * 2 + 1) * w + x * 2 + 1) * 4 + c] + 2) >> 2;
                int b = Sum(0), g = Sum(1), r = Sum(2);
                want[w * h + y * w + x * 2] = Clamp(((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128);
                want[w * h + y * w + x * 2 + 1] = Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128);
            }
        Nv12.FromBgra(bgra, w, h, w * 4, got);
        Assert.True(want.AsSpan().SequenceEqual(got));
    }
}
