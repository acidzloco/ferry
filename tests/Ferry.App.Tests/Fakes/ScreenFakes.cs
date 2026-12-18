using Ferry.App.Services;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.App.Tests.Fakes;

/// <summary>Runs posted actions at once (on whatever thread posts them).</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

/// <summary>Keeps every log line so tests can check what was (not) written.</summary>
public sealed class RecordingLog : ILog
{
    private readonly List<string> _lines = [];
    public IReadOnlyList<string> Lines { get { lock (_lines) return [.. _lines]; } }
    public void Info(string message) { lock (_lines) _lines.Add(message); }
    public void Error(string message, Exception? error = null) { lock (_lines) _lines.Add(message + " " + error?.Message); }
}

/// <summary>Synthetic frames every 20 ms (never the real screen).</summary>
public sealed class FakeScreenSource : IScreenSource
{
    private long _pts;
    private volatile bool _key = true;
    public static int Stops;

    public VideoConfig Start(ScreenScope scope, int maxBitrate) => new("h264", 1280, 720, 20, maxBitrate);

    public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
    {
        await Task.Delay(20, ct);
        var key = _key;
        _key = false;
        _pts += 50;
        return new EncodedFrame(_pts, key, new byte[] { 0, 0, 0, 1, (byte)(key ? 0x65 : 0x41) });
    }

    public void RequestKeyframe() => _key = true;
    public void SetBitrate(int bps) { }
    public void Stop() => Interlocked.Increment(ref Stops);
}

/// <summary>Synthetic sound: a small packet every 20 ms. Never touches a real device.</summary>
public sealed class FakeAppAudioSource : IAudioSource
{
    private long _pts;
    public static int Starts;
    public event Action<string>? DeviceChanged { add { } remove { } }
    public event Action<string>? Unavailable { add { } remove { } }
    public void Start() => Interlocked.Increment(ref Starts);

    public async ValueTask<EncodedAudio> NextAsync(CancellationToken ct)
    {
        await Task.Delay(20, ct);
        _pts += 20;
        return new EncodedAudio(_pts, new byte[] { 0xFC, 0xFF, 0xFE });
    }

    public void Stop() { }
}

/// <summary>Records injected input instead of moving the real mouse (thread-safe).</summary>
public sealed class AppRecordingInjector : IInputInjector
{
    private readonly List<string> _calls = [];
    public IReadOnlyList<string> Calls { get { lock (_calls) return [.. _calls]; } }
    private void Add(string c) { lock (_calls) _calls.Add(c); }
    public void SetArea(ScreenScope scope) => Add($"area {scope.MonitorIndex?.ToString() ?? "all"}");
    public void Pointer(PointerAction action, int x, int y, MouseButton button, int delta) => Add($"{action} {button} {x},{y}");
    public void Key(int vk, int scan, bool down, bool extended) => Add($"key {vk:X2} {(down ? "down" : "up")}");
}

/// <summary>No hotkey, no hook: only counts.</summary>
public sealed class AppFakeGuard : IHostInputGuard
{
    public int Starts, Stops;
    public event Action? StopRequested;
    public event Action? LocalMouse { add { } remove { } }
    public bool Start() { Interlocked.Increment(ref Starts); return true; }
    public void Stop() => Interlocked.Increment(ref Stops);
    public void PressHotkey() => StopRequested?.Invoke();
}
