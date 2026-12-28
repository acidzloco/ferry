namespace Ferry.Screen.Windows.Sound;

/// <summary>
/// Turns 48 kHz stereo down just enough, and only while it would go over full scale: cutting the tops off makes a bang crack and
/// boom. Anything below full scale passes unchanged, bit for bit. It looks ahead within each buffer, so it adds no delay.
/// </summary>
public sealed class PeakLimiter
{
    private const float Ceiling = 0.98f, Full = 1f;
    private const float Attack = 1f / 96;                              // from nothing to full reduction: 2 ms
    private static readonly float Release = 1f - MathF.Exp(-1f / (0.08f * 48_000)); // back again: about 80 ms
    private float _gain = 1f;
    private float[] _need = [];

    public void Apply(Span<float> stereo)
    {
        var n = stereo.Length / 2;
        var over = false;
        foreach (var v in stereo) if (Math.Abs(v) > Full) { over = true; break; }
        if (!over && _gain == 1f) return;
        if (_need.Length < n) _need = new float[n];
        var next = 1f;
        for (var i = n - 1; i >= 0; i--)
        {
            var peak = Math.Max(Math.Abs(stereo[2 * i]), Math.Abs(stereo[2 * i + 1]));
            next = Math.Min(peak > Ceiling ? Ceiling / peak : 1f, next + Attack);
            _need[i] = next;
        }
        for (var i = 0; i < n; i++)
        {
            var back = _gain + (1f - _gain) * Release;
            _gain = Math.Min(_need[i], back > 0.9999f ? 1f : back);
            stereo[2 * i] *= _gain;
            stereo[2 * i + 1] *= _gain;
        }
    }
}

/// <summary>Numbers about the sound that is sent, for finding out why it booms or cracks. Levels only, never samples.</summary>
public sealed class SoundLevels
{
    private long _samples, _over;
    private double _peak, _low, _mid, _loudLow, _loudMid;
    private double _l1, _l2, _m1, _m2;
    private double _blockLow, _blockMid;
    private int _block;
    private static readonly double A120 = 1 - Math.Exp(-2 * Math.PI * 120 / 48_000), A250 = 1 - Math.Exp(-2 * Math.PI * 250 / 48_000),
        A2000 = 1 - Math.Exp(-2 * Math.PI * 2000 / 48_000);

    public void Add(ReadOnlySpan<float> stereo)
    {
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            double l = stereo[i], r = stereo[i + 1];
            var peak = Math.Max(Math.Abs(l), Math.Abs(r));
            _peak = Math.Max(_peak, peak);
            if (peak > 1) _over++;
            _samples++;
            var x = (l + r) / 2;
            _l1 += A120 * (x - _l1);
            _l2 += A120 * (_l1 - _l2);
            _m1 += A2000 * (x - _m1);
            _m2 += A250 * (_m1 - _m2);
            _blockLow += _l2 * _l2;
            _blockMid += (_m1 - _m2) * (_m1 - _m2);
            if (++_block < 4800) continue;
            // The tenth of a second with the most bass: that is the bang, not the average.
            if (_blockLow > _loudLow) (_loudLow, _loudMid) = (_blockLow, _blockMid);
            (_low, _mid) = (_low + _blockLow, _mid + _blockMid);
            (_blockLow, _blockMid, _block) = (0, 0, 0);
        }
    }

    /// <summary>"loudest 1.32, 214 over full scale, bass +3 dB against the middle, +14 dB in the loudest bang"; null = nothing played.</summary>
    public string? Describe() => _samples == 0 || _peak == 0 ? null : string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"loudest {_peak:F2}, {_over} over full scale, bass {Db(_low, _mid):+0;-0;0} dB against the middle, {Db(_loudLow, _loudMid):+0;-0;0} dB in the loudest bang");

    private static double Db(double low, double mid) => 10 * Math.Log10((low + 1e-12) / (mid + 1e-12));
}
