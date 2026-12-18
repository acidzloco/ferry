using Android.Content;
using Android.Media;
using Ferry.Screen.Viewer;
using AFormat = Android.Media.AudioFormat;

namespace Ferry.Android.Platform;

/// <summary>
/// The host's sound through AudioTrack (48 kHz stereo PCM16, low-latency stream). Output only: Ferry never opens the
/// microphone. Losing audio focus (a call, another player) mutes until focus comes back; that mute is never saved and
/// doesn't override the user's own mute.
/// </summary>
public sealed class AudioTrackOutput(Context context) : IAudioOutput, IPcmSink
{
    private const int Rate = 48000;
    private AudioTrack? _track;
    private PcmPump? _pump;
    private AudioManager? _audio;
    private AudioFocusRequestClass? _focus;
    private short[] _write = [];
    private volatile bool _userMuted, _focusLost;

    public bool Muted
    {
        get => _userMuted;
        set { _userMuted = value; Apply(); }
    }

    public int LatencyMs => _track is { } t ? t.BufferSizeInFrames * 1000 / Rate : 0;

    public event Action<string>? Failed;

    public void Start(Func<Memory<short>, int> read)
    {
        _audio = context.GetSystemService(Context.AudioService) as AudioManager
            ?? throw new AudioUnavailableException("This phone has no sound service.");
        if (_audio.GetDevices(GetDevicesTargets.Outputs) is not { Length: > 0 })
            throw new AudioUnavailableException("This phone has no sound output.");
        var attributes = new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!;
        var format = new AFormat.Builder().SetSampleRate(Rate)!.SetChannelMask(ChannelOut.Stereo)!.SetEncoding(Encoding.Pcm16bit)!.Build()!;
        var min = AudioTrack.GetMinBufferSize(Rate, ChannelOut.Stereo, Encoding.Pcm16bit);
        try
        {
            _track = new AudioTrack.Builder()
                .SetAudioAttributes(attributes)!
                .SetAudioFormat(format)!
                .SetBufferSizeInBytes(Math.Max(min, 960 * 2 * 2 * 2))!
                .SetTransferMode(AudioTrackMode.Stream)!
                .SetPerformanceMode(AudioTrackPerformanceMode.LowLatency)!
                .Build();
        }
        catch (Java.Lang.Exception e) when (e is Java.Lang.UnsupportedOperationException or Java.Lang.IllegalArgumentException)
        {
            throw new AudioUnavailableException("This phone can't play the host's sound (" + e.GetType().Name + ").");
        }
        _focus = new AudioFocusRequestClass.Builder(AudioFocus.Gain)
            .SetAudioAttributes(attributes)!
            .SetOnAudioFocusChangeListener(new FocusListener(OnFocus))!
            .Build()!;
        _audio.RequestAudioFocus(_focus);
        _track.Play();
        _pump = new PcmPump(read, this);
        _pump.Failed += e => Failed?.Invoke("Sound stopped (" + e.GetType().Name + ").");
        Apply();
        _pump.Start();
    }

    private void OnFocus(AudioFocus change)
    {
        if (change == AudioFocus.Gain) _focusLost = false;
        else if (change is AudioFocus.Loss or AudioFocus.LossTransient or AudioFocus.LossTransientCanDuck) _focusLost = true;
        Apply();
    }

    private void Apply()
    {
        if (_pump is { } p) p.Muted = _userMuted || _focusLost;
    }

    /// <summary>Called on the pump thread; blocks while the device buffer is full (sets the pace).</summary>
    public void Write(ReadOnlySpan<short> samples)
    {
        if (_track is not { } track) return;
        if (_write.Length < samples.Length) _write = new short[samples.Length];
        samples.CopyTo(_write);
        var offset = 0;
        while (offset < samples.Length)
        {
            var n = track.Write(_write, offset, samples.Length - offset, WriteMode.Blocking);
            if (n < 0) throw new IOException("The sound device refused samples (" + n + ").");
            if (n == 0) return; // paused / stopping
            offset += n;
        }
    }

    public void Dispose()
    {
        var track = _track;
        try { track?.Pause(); track?.Flush(); } catch (Java.Lang.IllegalStateException) { /* not playing */ }
        _pump?.Dispose();
        _pump = null;
        if (track != null)
        {
            try { track.Stop(); } catch (Java.Lang.IllegalStateException) { /* never started */ }
            track.Release();
        }
        _track = null;
        if (_focus != null) _audio?.AbandonAudioFocusRequest(_focus);
        _focus = null;
    }

    private sealed class FocusListener(Action<AudioFocus> changed) : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        public void OnAudioFocusChange(AudioFocus focusChange) => changed(focusChange);
    }
}
