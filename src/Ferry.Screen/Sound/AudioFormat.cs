namespace Ferry.Screen.Sound;

/// <summary>The one sound format on the wire: 48 kHz stereo 16-bit, Opus 20 ms frames at 96 kbit/s.</summary>
public static class AudioFormat
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FrameMs = 20;
    /// <summary>Samples per channel in one frame.</summary>
    public const int FrameSamples = SampleRate / 1000 * FrameMs;
    public const int Bitrate = 96_000;
    /// <summary>Largest Opus packet for one frame (RFC 6716).</summary>
    public const int MaxPacket = 1275;
    public const string Codec = "opus";
}
