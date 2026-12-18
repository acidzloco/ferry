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
