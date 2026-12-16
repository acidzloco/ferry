using Concentus;
using Concentus.Enums;

namespace Ferry.Screen.Sound;

/// <summary>Opus encoder for one 20 ms stereo frame at a time (Concentus, managed only — never a native library).</summary>
public sealed class OpusFrameEncoder
{
    private readonly IOpusEncoder _encoder;

    public OpusFrameEncoder()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _encoder = OpusCodecFactory.CreateEncoder(AudioFormat.SampleRate, AudioFormat.Channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        _encoder.Bitrate = AudioFormat.Bitrate;
        _encoder.Complexity = 5;
    }

    /// <summary>Encodes 960 interleaved stereo samples; returns the packet length.</summary>
    public int Encode(ReadOnlySpan<short> stereo960, Span<byte> packet)
    {
        if (stereo960.Length != AudioFormat.FrameSamples * AudioFormat.Channels) throw new ArgumentException("One 20 ms stereo frame expected.", nameof(stereo960));
        return _encoder.Encode(stereo960, AudioFormat.FrameSamples, packet, Math.Min(packet.Length, AudioFormat.MaxPacket));
    }
}

/// <summary>Opus decoder for 20 ms stereo frames, with loss concealment.</summary>
public sealed class OpusFrameDecoder
{
    private readonly IOpusDecoder _decoder;

    public OpusFrameDecoder()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _decoder = OpusCodecFactory.CreateDecoder(AudioFormat.SampleRate, AudioFormat.Channels);
    }

    /// <summary>Decodes one packet into 960 interleaved stereo samples; returns samples per channel.</summary>
    public int Decode(ReadOnlySpan<byte> packet, Span<short> stereo960) =>
        _decoder.Decode(packet, stereo960, AudioFormat.FrameSamples, false);

    /// <summary>A plausible frame for a missing packet (Opus packet-loss concealment).</summary>
    public int Conceal(Span<short> stereo960) =>
        _decoder.Decode(ReadOnlySpan<byte>.Empty, stereo960, AudioFormat.FrameSamples, false);
}
