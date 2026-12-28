using AudioToolbox;
using AVFoundation;
using Ferry.Screen.Viewer;

namespace Ferry.iOS.Platform;

/// <summary>The host's sound through an audio queue (48 kHz stereo PCM16). Output only: Ferry never opens the microphone.</summary>
public sealed class AudioQueueOutput : IAudioOutput, IPcmSink
{
    private const int Rate = 48000, Buffers = 4, FrameMs = 20, BufferBytes = Rate / 1000 * FrameMs * 2 * 2;
    private readonly Queue<IntPtr> _free = new();
    private readonly SemaphoreSlim _ready = new(0);
    private OutputAudioQueue? _queue;
    private PcmPump? _pump;
    private volatile bool _muted, _stopped;

    public bool Muted
    {
        get => _muted;
        set { _muted = value; if (_pump is { } p) p.Muted = value; }
    }

    public int LatencyMs => Buffers * FrameMs;
    public event Action<string>? Failed;

    public unsafe void Start(Func<Memory<short>, int> read)
    {
        var session = AVAudioSession.SharedInstance();
        if (session.SetCategory(AVAudioSessionCategory.Playback) is { } refused) throw new AudioUnavailableException(refused.LocalizedDescription);
        if (session.SetActive(true) is { } busy) throw new AudioUnavailableException(busy.LocalizedDescription);
        var queue = new OutputAudioQueue(AudioStreamBasicDescription.CreateLinearPCM(Rate, 2, 16, false));
        queue.BufferCompleted += (_, e) => Free(e.IntPtrBuffer);
        for (var i = 0; i < Buffers; i++)
        {
            if (queue.AllocateBuffer(BufferBytes, out AudioQueueBuffer* buffer) != AudioQueueStatus.Ok)
            {
                queue.Dispose();
                throw new AudioUnavailableException("This phone can't play the host's sound.");
            }
            Free((IntPtr)buffer);
        }
        _queue = queue;
        _pump = new PcmPump(read, this) { Muted = _muted };
        _pump.Failed += e => Failed?.Invoke("Sound stopped (" + e.GetType().Name + ").");
        _pump.Start();
        if (queue.Start() != AudioQueueStatus.Ok) { Dispose(); throw new AudioUnavailableException("This phone can't play the host's sound."); }
    }

    private void Free(IntPtr buffer)
    {
        lock (_free) _free.Enqueue(buffer);
        _ready.Release();
    }

    /// <summary>On the pump thread; waits while every buffer is still playing (sets the pace).</summary>
    public unsafe void Write(ReadOnlySpan<short> samples)
    {
        while (samples.Length > 0 && !_stopped)
        {
            if (!_ready.Wait(200)) continue;
            if (_stopped || _queue is not { } queue) return;
            IntPtr buffer;
            lock (_free) buffer = _free.Dequeue();
            var n = Math.Min(samples.Length, BufferBytes / 2);
            var native = (AudioQueueBuffer*)buffer;
            samples[..n].CopyTo(new Span<short>((void*)native->AudioData, n));
            native->AudioDataByteSize = (uint)(n * 2);
            if (queue.EnqueueBuffer(buffer, n * 2, []) != AudioQueueStatus.Ok) throw new IOException("The sound device refused samples.");
            samples = samples[n..];
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _pump?.Dispose();
        _pump = null;
        _queue?.Stop(true);
        _queue?.Dispose();
        _queue = null;
    }
}
