using Ferry.Screen.Protocol;
using Ferry.Screen.Sound;

namespace Ferry.Screen.Viewer;

/// <summary>
/// The viewer's sound path: Opus decode → <see cref="AvSync"/> play time → <see cref="JitterBuffer"/> → the output's
/// pull. Packets come from the network reader, video timing from the decode loop, reads from the audio device thread.
/// </summary>
public sealed class ScreenAudio(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly AvSync _sync = new();
    private readonly JitterBuffer _buffer = new();
    private readonly OpusFrameDecoder _decoder = new();
    private readonly long _epoch = time.GetTimestamp();
    private short[]? _spare;

    public int OutputLatencyMs { get; set; }

    /// <summary>The viewer's sound level, 0–200 % (<see cref="SoundGain"/>), applied after the jitter buffer so sync
    /// never sees it. Read lock-free by the audio thread; a change ramps over the next read.</summary>
    public int LevelPercent { get => _level; set => _level = SoundGain.Clamp(value); }
    private volatile int _level = SoundGain.Default;
    private int _applied = SoundGain.Default;
    public bool Playing { get; private set; }
    public int OffsetMs { get { lock (_gate) return _sync.OffsetMs; } }
    public bool OverCap { get { lock (_gate) return _sync.OverCap; } }
    public int Late { get { lock (_gate) return _buffer.Late; } }
    public int QueuedMs { get { lock (_gate) return _buffer.QueuedMs(Now); } }
    /// <summary>When the last sound packet arrived (viewer clock), null if none since sound went on.</summary>
    public long? LastPacketMs { get { lock (_gate) return _lastPacket; } }
    private long? _lastPacket;

    /// <summary>The viewer's clock in ms (same one callers pass as arrival / shown times).</summary>
    public long Now => (long)time.GetElapsedTime(_epoch).TotalMilliseconds;

    public void OnState(AudioState state)
    {
        lock (_gate)
        {
            Playing = state.On && state.Codec == AudioFormat.Codec && state.SampleRate == AudioFormat.SampleRate
                && state.Channels == AudioFormat.Channels && state.FrameMs == AudioFormat.FrameMs;
            _buffer.Clear();
            _sync.Reset();
            _lastPacket = null;
        }
    }

    public void OnAudio(Audio packet, long arrivalMs)
    {
        lock (_gate)
        {
            if (!Playing) return;
            _lastPacket = arrivalMs;
            var pcm = new short[AudioFormat.FrameSamples * AudioFormat.Channels];
            try { _decoder.Decode(packet.Data.Span, pcm); }
            catch (Exception) { return; } // a corrupt packet is skipped (concealed on playback)
            var playAt = _sync.PlayAt(packet.PtsMs, arrivalMs, OutputLatencyMs + AudioFormat.FrameMs / 2);
            if (_sync.AnchorMovedMs < 0) _buffer.Shift(_sync.AnchorMovedMs); // picture got quicker: catch up now
            _buffer.Add(packet.PtsMs, pcm, playAt);
            var limit = (int)Math.Max(_sync.LastDelayMs, OutputLatencyMs + AudioFormat.FrameMs) + 100;
            if (_buffer.QueuedMs(arrivalMs) > limit) _sync.ShiftAnchor(_buffer.Trim(arrivalMs, limit - 100));
        }
    }

    public void OnVideoArrived(long pts, long arrivalMs) { lock (_gate) _sync.VideoArrived(pts, arrivalMs); }

    public void OnVideoShown(long pts, long localMs) { lock (_gate) _sync.VideoShown(pts, localMs); }

    /// <summary>Monitor switch, picture back after a pause, resync: drop what is queued and measure again.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _buffer.Clear();
            _sync.Reset();
        }
    }

    /// <summary>The output's pull: always fills <paramref name="stereo"/> (silence when nothing is due).</summary>
    public int Read(Span<short> stereo)
    {
        lock (_gate)
        {
            var now = Now + OutputLatencyMs;
            _buffer.Read(stereo, now, Conceal);
            if (_buffer.TakeUnderrun()) _sync.Underrun(now);
            var level = _level;
            SoundGain.Apply(stereo, _applied, level);
            _applied = level;
            return stereo.Length;
        }
    }

    private short[]? Conceal()
    {
        _spare ??= new short[AudioFormat.FrameSamples * AudioFormat.Channels];
        var pcm = new short[_spare.Length];
        try { _decoder.Conceal(pcm); }
        catch (Exception) { return null; }
        return pcm;
    }
}
