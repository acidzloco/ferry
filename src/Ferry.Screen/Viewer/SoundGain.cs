namespace Ferry.Screen.Viewer;

/// <summary>
/// The viewer's sound level: a linear gain on 16-bit stereo samples, 0–200 % (200 % = +6 dB). 100 % leaves the
/// samples untouched (bit-exact). Above 100 % loud peaks are softly limited by a stateless tanh knee at 0.8 of full
/// scale, so there's no clipping, no pumping and no added latency. A level change ramps linearly across one buffer.
/// </summary>
public static class SoundGain
{
    public const int Min = 0, Max = 200, Default = 100;
    private const double Knee = 0.8;

    public static int Clamp(int percent) => Math.Clamp(percent, Min, Max);

    /// <summary>Applies the level to interleaved stereo <paramref name="samples"/>, ramping from
    /// <paramref name="fromPercent"/> to <paramref name="toPercent"/> so the last frame is exactly at the new level.</summary>
    public static void Apply(Span<short> samples, int fromPercent, int toPercent)
    {
        fromPercent = Clamp(fromPercent);
        toPercent = Clamp(toPercent);
        if (fromPercent == Default && toPercent == Default) return;
        var frames = samples.Length / 2;
        for (var i = 0; i < frames; i++)
        {
            var g = (fromPercent + (toPercent - fromPercent) * (double)(i + 1) / frames) / 100.0;
            samples[2 * i] = Scale(samples[2 * i], g);
            samples[2 * i + 1] = Scale(samples[2 * i + 1], g);
        }
    }

    private static short Scale(short s, double g)
    {
        var x = s / 32768.0 * g;
        if (g > 1.0)
        {
            var a = Math.Abs(x);
            if (a > Knee) x = Math.Sign(x) * (Knee + (1 - Knee) * Math.Tanh((a - Knee) / (1 - Knee)));
        }
        return (short)Math.Clamp(Math.Round(x * 32768.0), short.MinValue, short.MaxValue);
    }
}
