namespace Ferry.Screen.Viewer;

/// <summary>H.264 Annex B byte streams (start-code delimited NAL units), as the host sends them: what a platform decoder
/// (Android MediaCodec) needs to know about a frame before feeding it.</summary>
public static class AnnexB
{
    public const int Slice = 1, Idr = 5, Sei = 6, Sps = 7, Pps = 8, Aud = 9;

    /// <summary>NAL units: type, offset of the NAL header byte, length without the start code.</summary>
    public static IReadOnlyList<(int Type, int Offset, int Length)> Units(ReadOnlySpan<byte> data)
    {
        var starts = new List<(int CodeStart, int Header)>();
        for (var i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1) continue;
            var codeStart = i > 0 && data[i - 1] == 0 ? i - 1 : i;
            starts.Add((codeStart, i + 3));
            i += 2;
        }
        var units = new List<(int, int, int)>(starts.Count);
        for (var k = 0; k < starts.Count; k++)
        {
            var header = starts[k].Header;
            if (header >= data.Length) break;
            var end = k + 1 < starts.Count ? starts[k + 1].CodeStart : data.Length;
            units.Add((data[header] & 0x1F, header, end - header));
        }
        return units;
    }

    public static bool HasIdr(ReadOnlySpan<byte> data)
    {
        foreach (var u in Units(data)) if (u.Type == Idr) return true;
        return false;
    }

    /// <summary>The frame's SPS and PPS, each with a 4-byte start code (MediaCodec csd-0 / csd-1); null if either is missing.</summary>
    public static (byte[] Sps, byte[] Pps)? ParameterSets(ReadOnlySpan<byte> data)
    {
        byte[]? sps = null, pps = null;
        foreach (var (type, offset, length) in Units(data))
        {
            if (type == Sps && sps == null) sps = WithStartCode(data.Slice(offset, length));
            else if (type == Pps && pps == null) pps = WithStartCode(data.Slice(offset, length));
        }
        return sps != null && pps != null ? (sps, pps) : null;
    }

    /// <summary>
    /// The displayed picture size from an SPS (with or without its start code): coded macroblocks minus the frame cropping.
    /// Null for anything that isn't a readable SPS (never throws).
    /// </summary>
    public static (int Width, int Height)? PictureSize(ReadOnlySpan<byte> sps)
    {
        if (sps.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 1])) sps = sps[4..];
        else if (sps.StartsWith((ReadOnlySpan<byte>)[0, 0, 1])) sps = sps[3..];
        if (sps.Length < 4 || (sps[0] & 0x1F) != Sps) return null;
        var rbsp = new List<byte>(sps.Length);
        for (var i = 1; i < sps.Length; i++)
        {
            if (i >= 3 && sps[i] == 3 && sps[i - 1] == 0 && sps[i - 2] == 0) continue; // emulation prevention
            rbsp.Add(sps[i]);
        }
        try
        {
            var r = new BitReader(rbsp);
            var profile = r.Bits(8);
            if (profile is not (66 or 77 or 88 or 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135))
                return null; // not an H.264 profile: garbage
            r.Bits(16); // constraint flags + level
            r.Ue(); // seq_parameter_set_id
            var chroma = 1;
            var separatePlanes = false;
            if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
            {
                chroma = (int)r.Ue();
                if (chroma > 3) return null;
                if (chroma == 3) separatePlanes = r.Bits(1) == 1;
                r.Ue(); r.Ue(); // bit depths
                r.Bits(1); // qpprime_y_zero_transform_bypass
                if (r.Bits(1) == 1) // seq_scaling_matrix_present
                    for (var i = 0; i < (chroma != 3 ? 8 : 12); i++)
                        if (r.Bits(1) == 1)
                        {
                            int last = 8, next = 8;
                            for (var j = 0; j < (i < 6 ? 16 : 64); j++)
                            {
                                if (next != 0) next = (last + (int)r.Se() + 256) % 256;
                                last = next == 0 ? last : next;
                            }
                        }
            }
            r.Ue(); // log2_max_frame_num_minus4
            var pocType = r.Ue();
            if (pocType == 0) r.Ue();
            else if (pocType == 1)
            {
                r.Bits(1); r.Se(); r.Se();
                var n = r.Ue();
                if (n > 255) return null;
                for (var i = 0u; i < n; i++) r.Se();
            }
            else if (pocType != 2) return null;
            r.Ue(); // max_num_ref_frames
            r.Bits(1); // gaps_in_frame_num_allowed
            var widthMbs = r.Ue() + 1;
            var heightMapUnits = r.Ue() + 1;
            var frameMbsOnly = (int)r.Bits(1);
            if (frameMbsOnly == 0) r.Bits(1); // mb_adaptive_frame_field
            r.Bits(1); // direct_8x8_inference
            long width = widthMbs * 16, height = (2 - frameMbsOnly) * heightMapUnits * 16;
            if (r.Bits(1) == 1) // frame_cropping
            {
                var (left, right, top, bottom) = (r.Ue(), r.Ue(), r.Ue(), r.Ue());
                int cropX, cropY;
                if (separatePlanes || chroma == 0) (cropX, cropY) = (1, 2 - frameMbsOnly);
                else (cropX, cropY) = (chroma == 3 ? 1 : 2, (chroma == 1 ? 2 : 1) * (2 - frameMbsOnly));
                width -= (left + right) * cropX;
                height -= (top + bottom) * cropY;
            }
            return width is > 0 and <= 16384 && height is > 0 and <= 16384 ? ((int)width, (int)height) : null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private sealed class BitReader(List<byte> data)
    {
        private int _bit;

        public uint Bits(int n)
        {
            uint v = 0;
            for (var i = 0; i < n; i++, _bit++)
            {
                if (_bit >> 3 >= data.Count) throw new EndOfStreamException();
                v = (v << 1) | (uint)((data[_bit >> 3] >> (7 - (_bit & 7))) & 1);
            }
            return v;
        }

        public uint Ue()
        {
            var zeros = 0;
            while (Bits(1) == 0)
                if (++zeros > 31) throw new EndOfStreamException();
            return zeros == 0 ? 0 : (uint)((1L << zeros) - 1 + Bits(zeros));
        }

        public int Se()
        {
            var k = Ue();
            return (k & 1) == 1 ? (int)((k + 1) / 2) : -(int)(k / 2);
        }
    }

    /// <summary>Splits a concatenated stream back into frames (access units): a new frame starts at a parameter set, SEI or
    /// delimiter after a slice, or at a slice whose first_mb_in_slice is 0 after a slice.</summary>
    public static IReadOnlyList<byte[]> AccessUnits(ReadOnlySpan<byte> stream)
    {
        var units = Units(stream);
        var frames = new List<byte[]>();
        var frameStart = -1;
        var hasSlice = false;
        foreach (var (type, offset, _) in units)
        {
            var codeStart = offset >= 4 && stream[offset - 4] == 0 && stream[offset - 3] == 0 && stream[offset - 2] == 0 ? offset - 4 : offset - 3;
            var vcl = type is Slice or Idr;
            var firstSliceOfPicture = vcl && offset + 1 < stream.Length && (stream[offset + 1] & 0x80) != 0;
            var startsNew = frameStart < 0 || (hasSlice && (type is Sei or Sps or Pps or Aud || firstSliceOfPicture));
            if (startsNew)
            {
                if (frameStart >= 0) frames.Add(stream[frameStart..codeStart].ToArray());
                frameStart = codeStart;
                hasSlice = false;
            }
            if (vcl) hasSlice = true;
        }
        if (frameStart >= 0) frames.Add(stream[frameStart..].ToArray());
        return frames;
    }

    private static byte[] WithStartCode(ReadOnlySpan<byte> nal)
    {
        var b = new byte[nal.Length + 4];
        b[3] = 1;
        nal.CopyTo(b.AsSpan(4));
        return b;
    }
}
