using System.Net.Sockets;
using System.Security.Authentication;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.App.ViewModels;

public enum ViewerState { Connecting, Waiting, Streaming, Ended, Failed }

/// <summary>Where to connect: the site's host and screen port, its screen pin, its login to prefill the prompt, and
/// whether its sound was muted last time.</summary>
public sealed record ScreenViewerTarget(string Title, string Host, int Port, string? Pin, string? User, string? Password, bool Muted = false);

/// <summary>
/// One "View screen" window: connects (key login first; asks for user/password or a share code only when the host
/// doesn't know this device), waits for the host to allow, then decodes frames for the window. View only. When the
/// host shares sound it plays here in step with the picture (<see cref="ScreenAudio"/>), with Mute.
/// </summary>
public sealed partial class ScreenViewerViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ScreenViewerTarget _target;
    private readonly Func<string?, IScreenConnection> _connect;
    private readonly Func<IScreenDecoder> _createDecoder;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _ui;
    private readonly Action<string> _savePin;
    private readonly TimeProvider _time;
    private readonly Action<bool>? _saveMuted;
    private readonly Func<IAudioOutput>? _createAudio;
    private readonly ScreenAudio? _audio;
    private readonly Lock _soundGate = new();
    private IAudioOutput? _output;
    /// <summary>Why there's no sound although the host sends it ("no sound device", "sound unavailable",
    /// "sound stopped"); null while sound works.</summary>
    private string? _soundProblem;
    private readonly ILog _log;
    private bool _overCapLogged;
    private readonly CancellationTokenSource _life = new();
    private IScreenConnection? _connection;
    private Task? _loop;
    private DecodedFrame? _pending;
    private int _disposed;

    public ScreenViewerViewModel(ScreenViewerTarget target, Func<string?, IScreenConnection> connect, Func<IScreenDecoder> createDecoder,
        IDialogService dialogs, IUiDispatcher ui, Action<string> savePin, TimeProvider? time = null,
        Action<bool>? saveMuted = null, Func<IAudioOutput>? createAudio = null, ILog? log = null)
    {
        _target = target;
        _connect = connect;
        _createDecoder = createDecoder;
        _dialogs = dialogs;
        _ui = ui;
        _savePin = savePin;
        _time = time ?? TimeProvider.System;
        _saveMuted = saveMuted;
        _createAudio = createAudio;
        _log = log ?? NullLog.Instance;
        _audio = createAudio == null ? null : new ScreenAudio(_time);
        IsMuted = target.Muted;
        Title = $"{target.Title} — screen";
    }

    public string Title { get; }

    [ObservableProperty] public partial ViewerState State { get; private set; } = ViewerState.Connecting;
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial string? Error { get; private set; }

    /// <summary>The host's screen is locked or can't be shown; the last picture stays up.</summary>
    [ObservableProperty] public partial bool IsHostPaused { get; private set; }

    public const string PausedText = "Host screen locked — waiting…";

    /// <summary>The host is sending sound and it is playing here (the Mute button shows).</summary>
    [ObservableProperty] public partial bool HasSound { get; private set; }

    /// <summary>Mute for this site, remembered; the sound keeps arriving so unmuting is instant.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteTip))]
    public partial bool IsMuted { get; private set; }

    public string MuteTip => IsMuted ? "Unmute sound" : "Mute sound";

    /// <summary>"sound 60 ms behind" / "sound 20 ms ahead" while playing, "no sound device", or empty.</summary>
    [ObservableProperty] public partial string SoundText { get; private set; } = "";

    partial void OnIsMutedChanged(bool value)
    {
        lock (_soundGate)
            if (_output != null) _output.Muted = value;
    }

    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
        _saveMuted?.Invoke(IsMuted);
    }

    /// <summary>A decoded picture for the window, raised on the UI thread (only the newest if the UI falls behind).</summary>
    public event Action<DecodedFrame>? FrameReady;

    /// <summary>Disconnect was pressed: the window should close.</summary>
    public event Action? CloseRequested;

    public bool IsStreaming => State == ViewerState.Streaming;

    partial void OnStateChanged(ViewerState value) => OnPropertyChanged(nameof(IsStreaming));

    /// <summary>Connects and starts streaming; returns once streaming (frames continue in the background) or failed.</summary>
    public async Task StartAsync()
    {
        State = ViewerState.Connecting;
        StatusText = $"Connecting to {_target.Host}…";
        var credentials = ScreenCredentials.None;
        var pin = _target.Pin;
        string? accepted = null;
        IScreenConnection connection;
        while (true)
        {
            connection = _connect(pin);
            _connection = connection;
            try
            {
                await connection.ConnectAsync(credentials, new Status(this), _life.Token);
                break;
            }
            catch (ScreenCredentialsRequiredException)
            {
                // The certificate was accepted already: don't ask about it again on the retry.
                if (connection.AcceptedFingerprint is { } fp) pin = accepted = fp;
                await connection.DisposeAsync();
                StatusText = "The host needs a sign-in for this device.";
                if (await _dialogs.AskScreenCredentialsAsync(_target.Host, _target.User, _target.Password) is not { } given)
                {
                    Fail("Not connected: no sign-in given.");
                    return;
                }
                credentials = given;
            }
            catch (OperationCanceledException)
            {
                await connection.DisposeAsync();
                return;
            }
            catch (Exception e)
            {
                await connection.DisposeAsync();
                Fail(Describe(e));
                return;
            }
        }

        if ((connection.AcceptedFingerprint ?? accepted) is { } pinNow) _savePin(pinNow);
        connection.PausedChanged += on =>
        {
            if (!on) _audio?.Reset(); // the picture is back: measure the lag again, drop sound queued before
            _ui.Post(() =>
            {
                if (State != ViewerState.Streaming) return; // a late note after the end must not cover the reason
                IsHostPaused = on;
                StatusText = on ? PausedText : "Streaming";
            });
        };
        if (_audio != null)
        {
            connection.AudioStateChanged += OnAudioState;
            connection.AudioReceived += packet => { if (Volatile.Read(ref _disposed) == 0) _audio.OnAudio(packet, _audio.Now); };
        }
        State = ViewerState.Streaming;
        StatusText = "Streaming";
        _loop = Task.Run(() => ReceiveAsync(connection, _life.Token));
    }

    /// <summary>The host started or stopped sending sound (reader thread). The output opens on the first start.</summary>
    private void OnAudioState(AudioState state)
    {
        var audio = _audio!;
        audio.OnState(state);
        bool playing;
        lock (_soundGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (audio.Playing && _output == null && _soundProblem == null)
            {
                IAudioOutput? output = null;
                try
                {
                    output = _createAudio!();
                    output.Muted = IsMuted;
                    output.Failed += reason => OnOutputFailed(output, reason);
                    output.Start(buffer => audio.Read(buffer.Span));
                    audio.OutputLatencyMs = output.LatencyMs;
                    _output = output;
                }
                catch (AudioUnavailableException)
                {
                    output?.Dispose();
                    _soundProblem = "no sound device";
                }
                catch (Exception e)
                {
                    // Whatever went wrong with sound, the picture goes on.
                    try { output?.Dispose(); } catch { /* already broken */ }
                    _soundProblem = "sound unavailable";
                    _log.Info($"Remote screen: sound unavailable: {e.Message}");
                }
            }
            playing = audio.Playing && _output != null;
        }
        var text = audio.Playing && _soundProblem != null ? _soundProblem : "";
        _ui.Post(() =>
        {
            HasSound = playing;
            SoundText = text;
        });
    }

    /// <summary>The output stopped by itself (device removed, audio service restarted): drop it, say so once.</summary>
    private void OnOutputFailed(IAudioOutput output, string reason)
    {
        lock (_soundGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _output != output) return;
            _output = null;
            _soundProblem = "sound stopped";
        }
        _ = Task.Run(() => { try { output.Dispose(); } catch { /* gone */ } }); // not on the device's own thread
        _log.Info($"Remote screen: sound stopped: {reason}");
        _ui.Post(() =>
        {
            HasSound = false;
            SoundText = "sound stopped";
        });
    }

    /// <summary>The readout for the status line: how far the sound is behind (+) or ahead of (−) the picture.</summary>
    private string SoundReadout()
    {
        if (_audio is not { Playing: true } audio) return "";
        if (_soundProblem is { } problem) return problem;
        // Silence on the host sends nothing, and the offset below only changes when a packet arrives: say so rather
        // than show a stale number.
        if (audio.LastPacketMs is not { } last || audio.Now - last > 1000) return "no sound coming in";
        var offset = audio.OffsetMs;
        if (audio.OverCap != _overCapLogged)
        {
            // Once per episode: sound would have to wait more than 400 ms for its picture, so it runs ahead.
            _overCapLogged = audio.OverCap;
            if (audio.OverCap) _log.Info($"Remote screen: the picture is more than 400 ms late; sound runs {-offset} ms ahead of it");
        }
        return offset >= 0 ? $"sound {offset} ms behind" : $"sound {-offset} ms ahead";
    }

    private string Describe(Exception e) => e switch
    {
        ScreenRefusedException r => Explain(r.Message),
        FingerprintMismatchException => $"The identity of {_target.Host} has CHANGED since last time, so Ferry did not connect or sign in. " +
                                        "This can mean someone is intercepting. If you reinstalled Ferry there, remove the site's screen pin by re-adding the site.",
        AuthenticationException a => a.Message,
        SocketException or IOException or TimeoutException => $"Could not reach {_target.Host}:{_target.Port}. Is remote screen turned on there? ({e.Message})",
        _ => $"Could not connect: {e.Message}",
    };

    /// <summary>The host's reason (Bye) in words for the viewer.</summary>
    private static string Explain(string reason) => reason switch
    {
        "stopped by host" => "The host stopped sharing.",
        "remote screen turned off" => "The host turned remote screen off.",
        "device revoked" => "The host removed this device.",
        "screen unavailable" => "The host's screen can't be shown right now (locked, at the sign-in screen, or the monitor is gone).",
        "host error" => "Something went wrong on the host; sharing stopped.",
        "busy" => "Someone else is already viewing this screen.",
        _ => reason.EndsWith('.') ? reason : $"Screen sharing ended: {reason}.",
    };

    private void Fail(string message)
    {
        Error = message;
        StatusText = message;
        IsHostPaused = false;
        State = ViewerState.Failed;
    }

    private async Task ReceiveAsync(IScreenConnection connection, CancellationToken ct)
    {
        var decoder = _createDecoder();
        var windowStart = _time.GetTimestamp();
        int frames = 0;
        long bytes = 0;
        var floor = new NetworkFloor(); // follows clock drift between the two PCs, so "lag" stays the real extra delay
        long lastDelay = 0;
        string? ended = null;
        connection.ConfigChanged += _ =>
        {
            floor.Reset(); // new stream timing after a monitor switch
            _audio?.Reset();
        };
        try
        {
            await foreach (var frame in connection.FramesAsync(ct))
            {
                var arrival = (long)_time.GetElapsedTime(0).TotalMilliseconds;
                var delay = arrival - frame.PtsMs;
                floor.See(delay, arrival);
                lastDelay = delay - floor.Value;
                _audio?.OnVideoArrived(frame.PtsMs, _audio.Now);
                frames++;
                bytes += frame.Data.Length;
                if (decoder.Decode(frame) is { } picture && Interlocked.Exchange(ref _pending, picture) == null)
                    _ui.Post(Deliver);
                var elapsed = _time.GetElapsedTime(windowStart);
                if (elapsed >= TimeSpan.FromSeconds(1))
                {
                    var sound = SoundReadout();
                    var text = $"{frames / elapsed.TotalSeconds:F0} fps · {bytes * 8 / elapsed.TotalSeconds / 1e6:F1} Mbit/s · lag {lastDelay} ms"
                        + (sound == "" ? "" : $" · {sound}");
                    _ui.Post(() =>
                    {
                        SoundText = sound;
                        if (State == ViewerState.Streaming && !IsHostPaused) StatusText = text;
                    });
                    (windowStart, frames, bytes) = (_time.GetTimestamp(), 0, 0);
                }
            }
            ended = "The host ended the stream.";
        }
        catch (ScreenEndedException e)
        {
            ended = Explain(e.Reason);
        }
        catch (OperationCanceledException) { }
        catch (DecoderFailedException e)
        {
            ended = e.Message;
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            ended = ct.IsCancellationRequested ? null : "Connection lost.";
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Anything else from the decoder or a picture: end with a reason rather than a frozen picture.
            ended = "The picture stopped: the video couldn't be shown. Open the screen again.";
        }
        finally
        {
            decoder.Dispose();
            await connection.DisposeAsync();
        }
        if (ended != null)
            _ui.Post(() =>
            {
                StatusText = ended;
                IsHostPaused = false; // nothing is coming back: show why it ended, not "waiting…"
                State = ViewerState.Ended;
            });
    }

    private void Deliver()
    {
        if (Interlocked.Exchange(ref _pending, null) is not { } frame) return;
        _audio?.OnVideoShown(frame.PtsMs, _audio.Now);
        FrameReady?.Invoke(frame);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_connection is { } c && State == ViewerState.Streaming)
        {
            try { await c.RequestKeyframeAsync(_life.Token); }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await DisposeAsync();
        CloseRequested?.Invoke();
    }

    /// <summary>Says goodbye to the host (Bye) and releases the decoder. Safe to call more than once.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _life.Cancel();
        if (_loop != null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { /* closing anyway */ }
        }
        if (_connection != null) await _connection.DisposeAsync(); // no-op if the loop already did it
        lock (_soundGate)
        {
            _output?.Dispose();
            _output = null;
        }
    }

    private sealed class Status(ScreenViewerViewModel vm) : IProgress<string>
    {
        public void Report(string value) => vm._ui.Post(() =>
        {
            vm.StatusText = value;
            if (value.StartsWith("Waiting", StringComparison.Ordinal)) vm.State = ViewerState.Waiting;
        });
    }
}
