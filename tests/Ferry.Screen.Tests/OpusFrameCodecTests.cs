using Ferry.Screen.Sound;

namespace Ferry.Screen.Tests;

public class OpusFrameCodecTests
{
    /// <summary>Synthetic 1 kHz stereo sine at -12 dBFS, frame by frame (continuous phase).</summary>
    internal static short[] Tone(int frame, double hz = 1000, double dbfs = -12)
    {
        var amp = 32767 * Math.Pow(10, dbfs / 20);
        var pcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        for (var i = 0; i < AudioFormat.FrameSamples; i++)
        {
            var t = (frame * AudioFormat.FrameSamples + i) / (double)AudioFormat.SampleRate;
            var v = (short)Math.Round(amp * Math.Sin(2 * Math.PI * hz * t));
            pcm[2 * i] = v;
            pcm[2 * i + 1] = v;
        }
        return pcm;
    }

    private static double Rms(ReadOnlySpan<short> s)
    {
        double sum = 0;
        foreach (var v in s) sum += (double)v * v;
        return Math.Sqrt(sum / s.Length);
    }

    [Fact]
    public void Opus_round_trip_keeps_a_tone()
    {
        var enc = new OpusFrameEncoder();
        var dec = new OpusFrameDecoder();
        var packet = new byte[AudioFormat.MaxPacket];
        var outPcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        for (var f = 0; f < 50; f++)
        {
            var pcm = Tone(f);
            var n = enc.Encode(pcm, packet);
            Assert.InRange(n, 1, AudioFormat.MaxPacket);
            Assert.Equal(AudioFormat.FrameSamples, dec.Decode(packet.AsSpan(0, n), outPcm));
            if (f < 5) continue; // codec warm-up
            var db = 20 * Math.Log10(Rms(outPcm) / Rms(pcm));
            Assert.InRange(db, -1.5, 1.5);
        }
    }

    [Fact]
    public void Conceal_gives_a_full_frame()
    {
        var dec = new OpusFrameDecoder();
        Assert.Equal(AudioFormat.FrameSamples, dec.Conceal(new short[AudioFormat.FrameSamples * AudioFormat.Channels]));
    }
}
