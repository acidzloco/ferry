namespace Ferry.Screen.Viewer;

/// <summary>
/// The smallest (arrival − pts) seen: the network's best case, clock offset between the two PCs included. It creeps up
/// by <see cref="CreepMsPerSecond"/> between lower samples, so the two clocks drifting apart (tens of ppm is normal)
/// is followed instead of building up as "lag".
/// </summary>
public sealed class NetworkFloor
{
    /// <summary>2 ms/s follows clocks up to 2000 ppm apart.</summary>
    public const double CreepMsPerSecond = 2;

    private double? _floor;
    private long _seenAt;

    public bool Known => _floor != null;

    /// <summary>The current floor, rounded (0 before the first sample).</summary>
    public long Value => (long)Math.Round(_floor ?? 0);

    /// <summary>Takes a sample of (arrival − pts) seen at <paramref name="nowMs"/>.</summary>
    public void See(long delay, long nowMs)
    {
        if (_floor is { } f)
        {
            var crept = f + Math.Max(0, nowMs - _seenAt) * CreepMsPerSecond / 1000;
            _floor = Math.Min(crept, delay);
        }
        else _floor = delay;
        _seenAt = Math.Max(_seenAt, nowMs);
    }

    public void Reset() => (_floor, _seenAt) = (null, 0);
}
