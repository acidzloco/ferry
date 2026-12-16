namespace Ferry.Screen.Windows.Codec;

/// <summary>Annex B helpers: which NAL unit types a frame holds.</summary>
internal static class H264
{
    public const int Idr = 5, Sps = 7, Pps = 8;

    public static IEnumerable<int> NalTypes(byte[] data)
    {
        for (var i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0) continue;
            if (data[i + 2] == 1) { yield return data[i + 3] & 0x1F; i += 2; }
            else if (data[i + 2] == 0 && i + 4 < data.Length && data[i + 3] == 1) { yield return data[i + 4] & 0x1F; i += 3; }
        }
    }
}
