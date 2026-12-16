using Ferry.Screen.Host;

namespace Ferry.Screen.Viewer;

/// <summary>A decoded picture: BGRA, top-down, Width * 4 bytes per row.</summary>
public sealed record DecodedFrame(long PtsMs, int Width, int Height, byte[] Bgra);

/// <summary>Turns the host's H.264 frames into pictures (Media Foundation on Windows, MediaCodec on Android).</summary>
public interface IScreenDecoder : IDisposable
{
    /// <summary>The picture for this frame, or null when there is none yet or the data was unusable.</summary>
    DecodedFrame? Decode(EncodedFrame frame);
}
