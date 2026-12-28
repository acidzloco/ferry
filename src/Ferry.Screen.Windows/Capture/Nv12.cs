using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Ferry.Screen.Windows.Capture;

/// <summary>BGRA → NV12 (BT.709, limited range), the input format of the H.264 encoders.</summary>
public static class Nv12
{
    public static int Size(int w, int h) => w * h * 3 / 2;

    /// <summary>Above Full HD the picture is split into bands for a few cores: 4K at 60 leaves 16 ms for everything.</summary>
    private const int Bands = 3;

    public static unsafe void FromBgra(ReadOnlySpan<byte> bgra, int w, int h, int stride, Span<byte> nv12)
    {
        if (w * h <= 1920 * 1200 || Environment.ProcessorCount < 4) { Rows(bgra, w, h, stride, nv12, 0, h); return; }
        if (bgra.Length < stride * (h - 1) + w * 4 || nv12.Length < Size(w, h)) throw new ArgumentException("The picture doesn't fit.");
        fixed (byte* from = bgra)
        fixed (byte* to = nv12)
        {
            var (src, dst, srcLength, dstLength) = ((nint)from, (nint)to, bgra.Length, nv12.Length);
            Parallel.For(0, Bands, new ParallelOptions { MaxDegreeOfParallelism = Bands }, i =>
                Rows(new ReadOnlySpan<byte>((void*)src, srcLength), w, h, stride, new Span<byte>((void*)dst, dstLength),
                    h / 2 * i / Bands * 2, i == Bands - 1 ? h : h / 2 * (i + 1) / Bands * 2));
        }
    }

    /// <summary>Rows <paramref name="first"/> (even) up to <paramref name="end"/>.</summary>
    private static void Rows(ReadOnlySpan<byte> bgra, int w, int h, int stride, Span<byte> nv12, int first, int end)
    {
        var yPlane = nv12[..(w * h)];
        var uv = nv12[(w * h)..];
        for (var y = first; y < end; y++)
        {
            var row = bgra.Slice(y * stride, w * 4);
            var yRow = yPlane.Slice(y * w, w);
            for (var x = LumaFast(row, yRow); x < w; x++)
            {
                int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                yRow[x] = Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);
            }
        }
        for (var y = first / 2; y < end / 2; y++)
        {
            var r0 = bgra.Slice(y * 2 * stride, w * 4);
            var r1 = bgra.Slice((y * 2 + 1) * stride, w * 4);
            var uvRow = uv.Slice(y * w, w);
            for (var x = ChromaFast(r0, r1, uvRow); x < w / 2; x++)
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

    /// <summary>Eight pixels at a time with the same whole-number sums as the plain loop (4K at 60 needs it). Returns how
    /// many pixels are done.</summary>
    private static int LumaFast(ReadOnlySpan<byte> bgra, Span<byte> y)
    {
        if (!Avx2.IsSupported) return 0;
        var end = y.Length & ~7;
        ref var from = ref MemoryMarshal.GetReference(bgra);
        ref var to = ref MemoryMarshal.GetReference(y);
        var pick = Vector256.Create(0x00FF00FF);
        var one = Vector256.Create(0x00010000); // the upper half of each green pair carries the rounding
        var kBr = Vector256.Create(16 | 47 << 16).AsInt16();
        var kG = Vector256.Create(157 | 128 << 16).AsInt16();
        var k16 = Vector256.Create(16);
        for (var x = 0; x < end; x += 8)
        {
            var px = Unsafe.ReadUnaligned<Vector256<int>>(ref Unsafe.Add(ref from, x * 4));
            var br = (px & pick).AsInt16();
            var g = (Vector256.ShiftRightLogical(px, 8) & Vector256.Create(0xFF) | one).AsInt16();
            var sum = Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(br, kBr) + Avx2.MultiplyAddAdjacent(g, kG), 8) + k16;
            var words = Sse41.PackUnsignedSaturate(sum.GetLower(), sum.GetUpper());
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, x), Sse2.PackUnsignedSaturate(words.AsInt16(), words.AsInt16()).AsUInt64().ToScalar());
        }
        return end;
    }

    /// <summary>Four colour pairs (a block of 8×2 pixels) at a time. Returns how many pairs are done.</summary>
    private static int ChromaFast(ReadOnlySpan<byte> r0, ReadOnlySpan<byte> r1, Span<byte> uv)
    {
        if (!Avx2.IsSupported) return 0;
        var end = uv.Length / 2 & ~3;
        ref var a = ref MemoryMarshal.GetReference(r0);
        ref var c = ref MemoryMarshal.GetReference(r1);
        ref var to = ref MemoryMarshal.GetReference(uv);
        var pick = Vector256.Create(0x00FF00FF);
        var low = Vector256.Create(0x00000000FFFFFFFFL).AsInt16();
        var two = Vector256.Create((short)2);
        var one = Vector256.Create(0x00010000).AsInt16();
        static Vector256<short> K(int lo, int hi) => Vector256.Create(lo & 0xFFFF | hi << 16).AsInt16();
        var (uBr, uG, vBr, vG) = (K(112, -26), K(-87, 128), K(-10, 112), K(-102, 128));
        var k128 = Vector256.Create(128);
        for (var x = 0; x < end; x += 4)
        {
            var p0 = Unsafe.ReadUnaligned<Vector256<int>>(ref Unsafe.Add(ref a, x * 8));
            var p1 = Unsafe.ReadUnaligned<Vector256<int>>(ref Unsafe.Add(ref c, x * 8));
            var br = ((p0 & pick) + (p1 & pick)).AsInt64();
            var g = ((Vector256.ShiftRightLogical(p0, 8) & Vector256.Create(0xFF)) + (Vector256.ShiftRightLogical(p1, 8) & Vector256.Create(0xFF))).AsInt64();
            // The neighbour to the right joins in, then (sum + 2) >> 2, as in the plain loop.
            var br4 = Vector256.ShiftRightLogical((br + Vector256.ShiftRightLogical(br, 32)).AsInt16() + two, 2) & low;
            var g4 = Vector256.ShiftRightLogical((g + Vector256.ShiftRightLogical(g, 32)).AsInt16() + two, 2) & Vector256.Create(0xFFFFL).AsInt16() | one;
            var u = Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(br4, uBr) + Avx2.MultiplyAddAdjacent(g4, uG), 8) + k128;
            var v = Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(br4, vBr) + Avx2.MultiplyAddAdjacent(g4, vG), 8) + k128;
            var pair = (u | Vector256.ShiftLeft(v, 8)).AsInt64();
            ref var o = ref Unsafe.Add(ref to, x * 2);
            Unsafe.WriteUnaligned(ref o, (ushort)pair.GetElement(0));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref o, 2), (ushort)pair.GetElement(1));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref o, 4), (ushort)pair.GetElement(2));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref o, 6), (ushort)pair.GetElement(3));
        }
        return end;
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
            for (var x = ToBgraFast(yRow, uvRow, o); x < w; x++)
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

    /// <summary>Eight pixels at a time, with the same whole-number sums as the plain loop, so the colours are the same to
    /// the last bit. Returns how many pixels of the row are done (0 on a CPU without 256-bit vectors).</summary>
    private static int ToBgraFast(ReadOnlySpan<byte> yRow, ReadOnlySpan<byte> uvRow, Span<byte> o)
    {
        if (!Vector256.IsHardwareAccelerated || !BitConverter.IsLittleEndian) return 0;
        var end = yRow.Length & ~7;
        if (uvRow.Length < end || o.Length < end * 4) return 0;
        ref var yRef = ref MemoryMarshal.GetReference(yRow);
        ref var uvRef = ref MemoryMarshal.GetReference(uvRow);
        ref var oRef = ref MemoryMarshal.GetReference(o);
        var pickU = Vector128.Create((byte)0, 0, 2, 2, 4, 4, 6, 6, 255, 255, 255, 255, 255, 255, 255, 255);
        var pickV = Vector128.Create((byte)1, 1, 3, 3, 5, 5, 7, 7, 255, 255, 255, 255, 255, 255, 255, 255);
        var k16 = Vector256.Create(16);
        var k128 = Vector256.Create(128);
        var alpha = Vector256.Create(unchecked((int)0xFF000000));
        for (var x = 0; x < end; x += 8)
        {
            var uv = Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref uvRef, x))).AsByte();
            var c = (Widen(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref yRef, x))).AsByte()) - k16) * 298 + k128;
            var u = Widen(Vector128.Shuffle(uv, pickU)) - k128;
            var v = Widen(Vector128.Shuffle(uv, pickV)) - k128;
            var b = ToByte(c + u * 541);
            var g = ToByte(c - u * 55 - v * 136);
            var r = ToByte(c + v * 459);
            var px = b | Vector256.ShiftLeft(g, 8) | Vector256.ShiftLeft(r, 16) | alpha;
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref oRef, x * 4), px);
        }
        return end;

        static Vector256<int> Widen(Vector128<byte> b8) => Vector256.WidenLower(Vector128.WidenLower(b8).ToVector256Unsafe()).AsInt32();
        static Vector256<int> ToByte(Vector256<int> v) =>
            Vector256.Min(Vector256.Max(Vector256.ShiftRightArithmetic(v, 8), Vector256<int>.Zero), Vector256.Create(255));
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
