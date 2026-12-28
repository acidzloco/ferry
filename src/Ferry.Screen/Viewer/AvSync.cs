namespace Ferry.Screen.Viewer;

/// <summary>
/// When to play each sound packet so it lines up with the picture (owner: sync wins). All times are ms on the viewer's
/// own clock; pts are the host's wire timeline. The viewer has no host clock, so it measures:
/// <list type="bullet">
/// <item>netMin — the smallest (arrival − pts) seen, i.e. the network's best case (clock offset included). It creeps
/// up by <see cref="NetworkFloor.CreepMsPerSecond"/> between lower samples, so the two PCs' clocks drifting apart (tens of ppm is
/// normal) is followed instead of piling up as "lag";</item>
/// <item>video lag — how much later than that the picture is actually shown (smoothed);</item>
/// <item>stall — how far the picture has fallen behind when frames stop coming (dropped, not decoded).</item>
/// </list>
/// Delay = max(video lag, stall) + jitter margin (60–100 ms), clamped 0…400 ms, counted on the host's timeline (pts +
/// netMin), never before the packet arrives: sound never waits longer than that after arriving, even if the picture is
/// later still (then it runs ahead, see <see cref="OverCap"/>).
/// </summary>
public sealed class AvSync
{
    public const int MarginMinMs = 60, MarginMaxMs = 100, MaxDelayMs = 400;
    /// <summary>A picture this much older than the sound counts as stalled (normal frame spacing stays under it).</summary>
    public const int StallGraceMs = 100;
    /// <summary>Re-anchor a continuous run when the wanted play time moves this far from the anchored one.</summary>
    public const int ReanchorMs = 25;
    /// <summary>Every move is heard. A picture that wobbles (a phone between 24 and 30 frames a second) moved the sound back and
    /// forth all the time. So a move back, soon after the last one, waits: while the sound is still between
    /// <see cref="MostAheadMs"/> and <see cref="MostBehindMs"/> of its picture (nobody sees that; the picture's age is smoothed, so some room is left) it must stay off for this long. Moves in one direction (the picture really got later) are still made at once.</summary>
    public const int PatienceMs = 2_000;
    public const int MostAheadMs = 15, MostBehindMs = 100;
    /// <summary>A move back within this time of the last one is a wobble.</summary>
    public const int WobbleMs = 10_000;
    /// <summary>A pts jump bigger than this (silence on the host) starts a new run.</summary>
    public const int GapMs = 200;
    private const double LagSmoothing = 0.1;
    private const int DecayAfterMs = 10_000;

    private readonly NetworkFloor _net = new();
    private double? _videoLag;
    private (long Pts, long Local)? _lastShown;
    private long? _anchor, _lastAudioPts;
    private long _lastUnderrun;
    private (long Since, int Side)? _off, _moved;

    public int MarginMs { get; private set; } = MarginMinMs;
    /// <summary>How far the sound is behind the picture (+) or ahead of it (−), for the last packet.</summary>
    public int OffsetMs { get; private set; }
    /// <summary>The picture is later than the 400 ms cap: sound is ahead of it by more than the margin.</summary>
    public bool OverCap { get; private set; }
    /// <summary>How far the last <see cref="PlayAt"/> moved a continuing run's anchor (− = earlier, + = later, 0 = kept or
    /// a fresh run). Sound already queued must move with it, or it stays behind until it drains.</summary>
    public long AnchorMovedMs { get; private set; }

    /// <summary>The delay (ms after the picture's best case) the last <see cref="PlayAt"/> aimed for.</summary>
    public long LastDelayMs { get; private set; }

    public void VideoArrived(long pts, long arrivalMs) => SeeNetwork(arrivalMs - pts, arrivalMs);

    public void VideoShown(long pts, long localMs)
    {
        _lastShown = (pts, localMs);
        if (!_net.Known) return;
        var sample = localMs - pts - _net.Value;
        _videoLag = _videoLag is { } lag ? lag + LagSmoothing * (sample - lag) : sample;
    }

    /// <summary>Wanted delay (ms after arrival) for a packet; updates <see cref="OffsetMs"/>/<see cref="OverCap"/>.</summary>
    public long DelayFor(long audioPts, long arrivalMs)
    {
        SeeNetwork(arrivalMs - audioPts, arrivalMs);
        if (MarginMs > MarginMinMs && arrivalMs - _lastUnderrun >= DecayAfterMs)
        {
            MarginMs = Math.Max(MarginMinMs, MarginMs - 10);
            _lastUnderrun = arrivalMs;
        }
        var videoLag = Math.Max(0, (long)Math.Round(_videoLag ?? 0));
        var stall = _lastShown is { } shown ? Math.Max(0, arrivalMs - Net - shown.Pts - StallGraceMs) : 0;
        var effective = Math.Max(videoLag, stall);
        var raw = effective + MarginMs;
        OverCap = raw > MaxDelayMs;
        var delay = Math.Clamp(raw, 0, MaxDelayMs);
        OffsetMs = (int)(delay - effective);
        return delay;
    }

    /// <summary>Local time to play a packet: on the host's timeline (pts + the network's best case), as late as its
    /// picture plus the margin — so a sound block, which can only be sent after it has played, is not later than its
    /// picture by that capture time — but never before it arrived. A continuous run keeps one anchor (pts → time), so
    /// packets don't wobble with network jitter; a new run starts after a gap, a reset, or when the wanted time drifts
    /// past <see cref="ReanchorMs"/>.</summary>
    /// <param name="earliestAfterArrivalMs">The soonest a packet can be heard after it arrives (the output device's
    /// latency plus half a frame): play time is never set before that, or the packet would only be dropped as late.</param>
    public long PlayAt(long audioPts, long arrivalMs, long earliestAfterArrivalMs = 0)
    {
        var delay = LastDelayMs = DelayFor(audioPts, arrivalMs);
        var pictureAt = audioPts + Net + (delay - OffsetMs); // when this moment's picture is on screen
        var wanted = Math.Max(audioPts + Net + delay, arrivalMs + earliestAfterArrivalMs);
        OffsetMs = (int)(wanted - pictureAt); // the real offset, also when the sound path is the slow one
        var newRun = _anchor is not { } anchor || _lastAudioPts is not { } last || Math.Abs(audioPts - last) > GapMs
            || MustMove(wanted - (audioPts + anchor), audioPts + anchor - pictureAt, arrivalMs + earliestAfterArrivalMs - (audioPts + anchor), arrivalMs);
        var continuing = _anchor != null && _lastAudioPts is { } prev && Math.Abs(audioPts - prev) <= GapMs;
        if (newRun)
        {
            _off = null;
            _moved = continuing && _anchor is { } from ? (arrivalMs, Math.Sign(wanted - audioPts - from)) : null;
        }
        AnchorMovedMs = newRun && continuing ? wanted - audioPts - _anchor!.Value : 0;
        if (newRun) _anchor = wanted - audioPts;
        _lastAudioPts = Math.Max(audioPts, newRun ? audioPts : _lastAudioPts!.Value);
        return audioPts + _anchor!.Value;
    }

    /// <param name="by">How far the wanted time is from the anchored one.</param>
    /// <param name="behind">How far the sound would be behind its picture if it did not move.</param>
    /// <param name="tooEarly">How much later than the anchored time this packet can be heard at the soonest.</param>
    private bool MustMove(long by, long behind, long tooEarly, long nowMs)
    {
        if (Math.Abs(by) <= ReanchorMs) { _off = null; return false; }
        if (behind is < -MostAheadMs or > MostBehindMs || tooEarly > ReanchorMs) return true;
        var side = Math.Sign(by);
        if (_moved is not { } last || last.Side == side || nowMs - last.Since > WobbleMs) return true;
        if (_off is not { } off || off.Side != side) { _off = (nowMs, side); return false; }
        return nowMs - off.Since >= PatienceMs;
    }

    /// <summary>The buffer cut its queue: move the anchor earlier by the same amount.</summary>
    public void ShiftAnchor(long ms) { if (_anchor != null) _anchor -= ms; }

    /// <summary>The output ran dry: allow more jitter.</summary>
    public void Underrun(long nowMs)
    {
        MarginMs = Math.Min(MarginMaxMs, MarginMs + 20);
        _lastUnderrun = nowMs;
    }

    /// <summary>New timing (monitor switch, picture back after a pause, resync): measure again from scratch.</summary>
    public void Reset()
    {
        _net.Reset();
        _videoLag = null;
        _lastShown = null;
        _anchor = null;
        _lastAudioPts = null;
        (_off, _moved) = (null, null);
    }

    private long Net => _net.Value;

    private void SeeNetwork(long delay, long nowMs) => _net.See(delay, nowMs);
}
