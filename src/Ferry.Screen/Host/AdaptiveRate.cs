namespace Ferry.Screen.Host;

/// <summary>
/// Bitrate for a link of unknown quality: 25% down on a dropped frame or ack lag over 500 ms (at most once a second),
/// 10% up after 5 s of lag under 150 ms, always within [min, max]. Lag is measured above the lowest ack lag seen
/// (the link's own round trip, at most 400 ms), so a slow but steady link (Tailscale over mobile data) is not mistaken for congestion.
/// </summary>
public sealed class AdaptiveRate
{
    private static readonly TimeSpan HighLag = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LowLag = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan DownEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan UpAfter = TimeSpan.FromSeconds(5);
    /// <summary>No real link's round trip is longer: a stalled first ack must not be taken as "normal".</summary>
    private static readonly TimeSpan MaxBaseline = TimeSpan.FromMilliseconds(400);

    private readonly int _min, _max;
    private readonly TimeProvider _time;
    private DateTimeOffset _lastDown = DateTimeOffset.MinValue;
    private DateTimeOffset _goodSince;
    private TimeSpan? _baseline;

    public AdaptiveRate(int min = 1_000_000, int max = 4_000_000, TimeProvider? time = null)
    {
        _min = min;
        _max = Math.Max(min, max);
        _time = time ?? TimeProvider.System;
        Current = _max;
        _goodSince = _time.GetUtcNow();
    }

    public int Current { get; private set; }

    public int OnSample(TimeSpan ackLag, bool dropped)
    {
        var now = _time.GetUtcNow();
        if (!dropped) _baseline = TimeSpan.FromTicks(Math.Min(Math.Min(_baseline?.Ticks ?? long.MaxValue, ackLag.Ticks), MaxBaseline.Ticks));
        ackLag -= _baseline ?? TimeSpan.Zero; // queueing delay on top of the round trip
        if (dropped || ackLag > HighLag)
        {
            _goodSince = now;
            if (now - _lastDown >= DownEvery)
            {
                Current = Math.Max(_min, (int)(Current * 3L / 4));
                _lastDown = now;
            }
        }
        else if (ackLag < LowLag)
        {
            if (now - _goodSince >= UpAfter)
            {
                Current = Math.Min(_max, (int)(Current * 11L / 10));
                _goodSince = now;
            }
        }
        else _goodSince = now;
        return Current;
    }
}
