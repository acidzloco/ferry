using Ferry.Screen.Sound;

namespace Ferry.Screen.Viewer;

/// <summary>
/// Decoded 20 ms frames waiting for their play time, in pts order. <see cref="Read"/> fills an output block: a frame
/// plays when it is due (within half a frame), a frame whose time has passed is dropped (late), and when the next frame
/// is missing while playing, up to 3 concealed frames fill in before silence. Not thread-safe (ScreenAudio locks).
/// </summary>
public sealed class JitterBuffer
{
    public const int FrameMs = AudioFormat.FrameMs;
    private const int SamplesPerMs = AudioFormat.SampleRate / 1000 * AudioFormat.Channels;
    private const int MaxConceal = 3;

    private readonly SortedList<long, (short[] Pcm, long PlayAt)> _frames = [];
    private short[]? _current;
    private int _position, _concealRun;
    private bool _playing, _underrun, _skipPlanned;

    public int Late { get; private set; }
    public int Dropped { get; private set; }
    public int Concealed { get; private set; }

    public void Add(long pts, short[] pcm, long playAtMs)
    {
        if (!_frames.ContainsKey(pts)) _frames.Add(pts, (pcm, playAtMs));
    }

    /// <summary>Ms of sound queued from <paramref name="nowMs"/> to the end of the newest frame.</summary>
    public int QueuedMs(long nowMs)
    {
        var current = _current == null ? 0 : (_current.Length - _position) / SamplesPerMs;
        if (_frames.Count == 0) return current;
        return (int)Math.Max(current, _frames.Values[^1].PlayAt + FrameMs - nowMs + current);
    }

    /// <summary>Moves every queued frame's play time by <paramref name="ms"/> (the run was re-anchored). Frames whose
    /// time has now passed are skipped on the next <see cref="Read"/>: sync wins over playing every sample.</summary>
    public void Shift(long ms)
    {
        _skipPlanned = true; // the frames this makes late are skipped on purpose, not a sign of jitter
        for (var i = 0; i < _frames.Count; i++)
        {
            var (pcm, at) = _frames.Values[i];
            _frames[_frames.Keys[i]] = (pcm, at + ms);
        }
    }

    /// <summary>Drops the oldest frames until at most <paramref name="targetMs"/> remain, and brings the rest forward so
    /// the first is due now. Returns how far they moved (ms), so the anchor can follow.</summary>
    public long Trim(long nowMs, int targetMs)
    {
        while (_frames.Count * FrameMs > targetMs && _frames.Count > 0)
        {
            _frames.RemoveAt(0);
            Dropped++;
        }
        if (_frames.Count == 0) return 0;
        var shift = Math.Max(0, _frames.Values[0].PlayAt - nowMs);
        for (var i = 0; i < _frames.Count; i++)
        {
            var (pcm, at) = _frames.Values[i];
            _frames[_frames.Keys[i]] = (pcm, at - shift);
        }
        return shift;
    }

    /// <summary>Fills <paramref name="stereo"/> (interleaved 48 kHz) as of <paramref name="nowMs"/>; silence where nothing is due.</summary>
    public void Read(Span<short> stereo, long nowMs, Func<short[]?>? conceal)
    {
        var pos = 0;
        while (pos < stereo.Length)
        {
            if (_current != null && _position < _current.Length)
            {
                var n = Math.Min(stereo.Length - pos, _current.Length - _position);
                _current.AsSpan(_position, n).CopyTo(stereo[pos..]);
                (pos, _position) = (pos + n, _position + n);
                continue;
            }
            _current = null;
            var t = nowMs + pos / SamplesPerMs;
            while (_frames.Count > 0 && _frames.Values[0].PlayAt + FrameMs <= t)
            {
                _frames.RemoveAt(0);
                Late++;
                if (!_skipPlanned) _underrun = true; // sound arrived too late to play: allow more margin
            }
            if (_frames.Count > 0 && _frames.Values[0].PlayAt <= t + FrameMs / 2)
            {
                (_current, _position) = (_frames.Values[0].Pcm, 0);
                _frames.RemoveAt(0);
                (_playing, _concealRun) = (true, 0);
                continue;
            }
            if (_playing && _concealRun < MaxConceal && conceal?.Invoke() is { } filler)
            {
                (_current, _position) = (filler, 0);
                // Only "nothing arrived" is an underrun; a queued frame that isn't due yet is a planned gap (re-anchor).
                if (_concealRun++ == 0 && _frames.Count == 0) _underrun = true;
                Concealed++;
                continue;
            }
            _playing = false;
            var silenceMs = _frames.Count > 0 ? Math.Max(1, _frames.Values[0].PlayAt - t) : int.MaxValue;
            var samples = (int)Math.Min(stereo.Length - pos, silenceMs * SamplesPerMs);
            stereo.Slice(pos, samples).Clear();
            pos += samples;
        }
        _skipPlanned = false;
    }

    /// <summary>True once after the output ran dry while playing because nothing had arrived (not for a planned gap).</summary>
    public bool TakeUnderrun()
    {
        var u = _underrun;
        _underrun = false;
        return u;
    }

    public void Clear()
    {
        _frames.Clear();
        _current = null;
        (_playing, _concealRun) = (false, 0);
    }
}
