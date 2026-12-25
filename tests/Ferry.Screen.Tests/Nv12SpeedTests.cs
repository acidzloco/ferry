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
}
