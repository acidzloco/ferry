using Ferry.Screen.Sound;

namespace Ferry.Screen.Viewer;

/// <summary>Where a pull-style <see cref="IAudioOutput"/> puts sound: a blocking write to the device (Android AudioTrack).</summary>
public interface IPcmSink
{
    void Write(ReadOnlySpan<short> samples);
}

/// <summary>The writer thread of a pull-style audio output: pulls one frame from <c>read</c>, writes it to the sink (which
/// sets the pace), forever. Muted writes silence but still pulls, so the stream keeps moving (the PC's contract).</summary>
public sealed class PcmPump(Func<Memory<short>, int> read, IPcmSink sink, int frameSamples = AudioFormat.FrameSamples * AudioFormat.Channels) : IDisposable
{
    private readonly short[] _buffer = new short[frameSamples];
    private volatile bool _running;
    private volatile bool _muted;
    private Thread? _thread;

    public bool Muted { get => _muted; set => _muted = value; }

    /// <summary>Raised on the pump thread when read or write throws; the pump stops.</summary>
    public event Action<Exception>? Failed;

    public void Start()
    {
        if (_thread != null) throw new InvalidOperationException("Already started.");
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Ferry sound out" };
        _thread.Start();
    }

    private void Loop()
    {
        try
        {
            while (_running)
            {
                var n = Math.Clamp(read(_buffer), 0, _buffer.Length);
                if (_muted) Array.Clear(_buffer);
                else if (n < _buffer.Length) Array.Clear(_buffer, n, _buffer.Length - n);
                if (!_running) break;
                sink.Write(_buffer);
            }
        }
        catch (Exception e)
        {
            if (_running) Failed?.Invoke(e);
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread?.Join(TimeSpan.FromSeconds(1));
    }
}
