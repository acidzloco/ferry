using System.Runtime.InteropServices;
using Ferry.Screen.Sound;
using Ferry.Screen.Viewer;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Ferry.Screen.Windows.Sound;

/// <summary>Plays the host's sound on this PC's default output device (shared mode, 48 kHz stereo 16-bit).</summary>
public sealed class WasapiAudioOutput : IAudioOutput
{
    private WasapiPlayer? _player;

    public bool Muted { get; set; }
    public int LatencyMs { get; private set; }

    public void Start(Func<Memory<short>, int> read)
    {
        MMDevice? device;
        using (var e = new MMDeviceEnumerator())
            if (!e.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out device)) throw new AudioUnavailableException("no sound device");
        try
        {
            _player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithLatency(40).Build();
            _player.Init(new Pull(this, read));
            _player.Play();
            LatencyMs = _player.LatencyMilliseconds;
        }
        catch (COMException e)
        {
            _player?.Dispose();
            _player = null;
            throw new AudioUnavailableException(e.Message);
        }
    }

    public void Dispose()
    {
        try { _player?.Stop(); } catch { /* device gone */ }
        _player?.Dispose();
        _player = null;
    }

    private sealed class Pull(WasapiAudioOutput output, Func<Memory<short>, int> read) : IWaveProvider
    {
        private short[] _scratch = [];
        public WaveFormat WaveFormat { get; } = new(AudioFormat.SampleRate, 16, AudioFormat.Channels);

        public int Read(Span<byte> buffer)
        {
            var count = buffer.Length / 2;
            if (_scratch.Length < count) _scratch = new short[count];
            read(_scratch.AsMemory(0, count)); // always pull, muted or not, so the stream keeps its pace
            if (output.Muted) buffer.Clear();
            else MemoryMarshal.AsBytes(_scratch.AsSpan(0, count)).CopyTo(buffer);
            return buffer.Length;
        }
    }
}
