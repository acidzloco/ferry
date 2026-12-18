using Ferry.Screen.Viewer;
using Ferry.Screen.Windows.Codec;

namespace Ferry.Screen.Tests.TestUtil;

/// <summary>The phone's Device check clip: 60 frames, 320×240, 30 fps, solid #5FE3C0, made by the PC's own encoder.</summary>
internal static class CheckClip
{
    public const int Width = 320, Height = 240, Fps = 30, FrameCount = 60;
    public const byte R = 0x5F, G = 0xE3, B = 0xC0;

    public static byte[] Make()
    {
        var bgra = new byte[Width * Height * 4];
        for (var i = 0; i < bgra.Length; i += 4) { bgra[i] = B; bgra[i + 1] = G; bgra[i + 2] = R; bgra[i + 3] = 255; }
        var nv12 = TestPattern.Nv12Of(bgra, Width, Height);
        using var enc = new MfH264Encoder(Width, Height, Fps, 500_000, EncoderChoice.SoftwareOnly);
        var output = new MemoryStream();
        for (var i = 0; i < FrameCount; i++)
            if (enc.Encode(nv12, i * 1000L / Fps) is { } f) output.Write(f.Data.Span);
        foreach (var f in enc.Drain()) output.Write(f.Data.Span);
        return output.ToArray();
    }

    public static void Write(string path) => File.WriteAllBytes(path, Make());

    public static IReadOnlyList<byte[]> Frames(byte[] clip) => AnnexB.AccessUnits(clip);
}
