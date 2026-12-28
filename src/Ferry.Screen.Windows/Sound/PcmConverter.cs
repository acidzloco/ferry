using Ferry.Screen.Sound;
using NAudio.Dsp;

namespace Ferry.Screen.Windows.Sound;

/// <summary>
/// Whatever the output device mixes (any rate, mono to 7.1, float) → 48 kHz stereo 16-bit in exact 20 ms frames.
/// More than two channels: front L/R plus half the centre, where there is one (the third channel of a PlayStation controller is
/// its vibration, not a centre). What would go over full scale is turned down for a moment instead of cut off; mono is copied to both sides. Resampling: NAudio's WDL
/// resampler (managed).
/// </summary>
public sealed class PcmConverter
{
    private const int OutRate = AudioFormat.SampleRate;
    private readonly int _inRate, _inChannels, _centre;
    private readonly PeakLimiter _limiter = new();
    private float[] _out32 = [];
    private readonly WdlResampler? _resampler;
    private readonly Queue<short> _out = new();
    private float[] _stereo = [], _resampled = [];

    /// <param name="channelMask">Windows' own list of what the channels are (dwChannelMask); 0 = not told.</param>
    public PcmConverter(int inRate, int inChannels, int channelMask = 0)
    {
        if (inRate <= 0 || inChannels <= 0) throw new ArgumentOutOfRangeException(nameof(inRate));
        (_inRate, _inChannels) = (inRate, inChannels);
        _centre = CentreOf(inChannels, channelMask);
        if (inRate != OutRate)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 2, false, 0, 0);
            _resampler.SetFilterParms(0.97f, 0.707f);
            _resampler.SetFeedMode(true);
            _resampler.SetRates(inRate, OutRate);
        }
    }

    /// <summary>Which channel is the front centre; -1 = none.</summary>
    internal static int CentreOf(int channels, int mask)
    {
        const int frontCentre = 0x4;
        if (channels < 3) return -1;
        if (mask == 0) return channels == 4 ? -1 : 2; // four are front and back, as good as always
        if ((mask & frontCentre) == 0) return -1;
        var at = System.Numerics.BitOperations.PopCount((uint)(mask & (frontCentre - 1)));
        return at < channels ? at : -1;
    }

    /// <summary>Interleaved float samples in the device's channel layout.</summary>
    public void Push(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / _inChannels;
        if (frames == 0) return;
        if (_stereo.Length < frames * 2) _stereo = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var s = interleaved.Slice(i * _inChannels, _inChannels);
            float l, r;
            if (_inChannels == 1) l = r = s[0];
            else if (_inChannels == 2) (l, r) = (s[0], s[1]);
            else
            {
                var c = _centre < 0 ? 0f : 0.5f * s[_centre];
                (l, r) = (s[0] + c, s[1] + c);
            }
            _stereo[2 * i] = l;
            _stereo[2 * i + 1] = r;
        }
        ReadOnlySpan<float> stereo = _stereo.AsSpan(0, frames * 2);
        if (_resampler != null)
        {
            var want = _resampler.ResamplePrepare(frames, 2, out var input);
            stereo[..(Math.Min(want, frames) * 2)].CopyTo(input);
            var maxOut = (int)((long)frames * OutRate / _inRate) + 64;
            if (_resampled.Length < maxOut * 2) _resampled = new float[maxOut * 2];
            var made = _resampler.ResampleOut(_resampled, Math.Min(want, frames), maxOut, 2);
            stereo = _resampled.AsSpan(0, made * 2);
        }
        if (_out32.Length < stereo.Length) _out32 = new float[stereo.Length];
        var ready = _out32.AsSpan(0, stereo.Length);
        stereo.CopyTo(ready);
        Levels.Add(ready);
        _limiter.Apply(ready);
        foreach (var v in ready) _out.Enqueue((short)Math.Clamp(MathF.Round(v * 32767f), short.MinValue, short.MaxValue));
    }

    /// <summary>What went through, before the limiter. Not thread-safe, as the rest.</summary>
    internal SoundLevels Levels { get; } = new();

    /// <summary>Takes one 20 ms stereo frame (960 × 2 samples) when there is enough.</summary>
    public bool TryTakeFrame(Span<short> stereo960)
    {
        if (_out.Count < stereo960.Length) return false;
        for (var i = 0; i < stereo960.Length; i++) stereo960[i] = _out.Dequeue();
        return true;
    }

    /// <summary>Samples waiting for the next frame (per channel).</summary>
    public int Pending => _out.Count / 2;

    /// <summary>Forget a partial frame (after silence).</summary>
    public void Clear() => _out.Clear();
}
