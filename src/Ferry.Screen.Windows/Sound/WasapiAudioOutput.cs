using System.Runtime.InteropServices;
using Ferry.Screen.Sound;
using Ferry.Screen.Viewer;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Ferry.Screen.Windows.Sound;

/// <summary>Plays the host's sound on this PC's default output device (shared mode, 48 kHz stereo 16-bit). With
/// default-device stream routing Windows moves the stream when the default changes (headphones in or out); if that
/// isn't available it plays on the device that was the default at start.</summary>
public sealed class WasapiAudioOutput : IAudioOutput
{
    private WasapiPlayer? _player;

    public bool Muted { get; set; }
    public int LatencyMs { get; private set; }
    public event Action<string>? Failed;
    /// <summary>True when Windows routes the stream to whatever the default device is (headphones in/out).</summary>
    public bool FollowsDefaultDevice { get; private set; }

    public void Start(Func<Memory<short>, int> read)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device)) throw new AudioUnavailableException("no sound device");
        using (device)
        {
            try
            {
                _player = Open(b => b.WithDefaultDeviceStreamRouting(), read, async: true);
                FollowsDefaultDevice = true;
            }
            catch (Exception)
            {
                try { _player = Open(b => b.WithDevice(device), read); }
                catch (COMException e) { throw new AudioUnavailableException(e.Message); }
            }
        }
        LatencyMs = _player.LatencyMilliseconds;
    }

    private WasapiPlayer Open(Func<WasapiPlayerBuilder, WasapiPlayerBuilder> target, Func<Memory<short>, int> read, bool async = false)
    {
        var builder = target(new WasapiPlayerBuilder()).WithSharedMode().WithLatency(40);
        // Stream routing is activated asynchronously; Start runs on a background thread, and Task.Run keeps any
        // synchronization context out of the wait.
        var player = async ? Task.Run(builder.BuildAsync).GetAwaiter().GetResult() : builder.Build();
        try
        {
            player.Init(new Pull(this, read));
            player.PlaybackStopped += (_, e) => { if (e.Exception != null) Failed?.Invoke(e.Exception.Message); };
            player.Play();
            return player;
        }
        catch
        {
            player.Dispose();
            throw;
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
