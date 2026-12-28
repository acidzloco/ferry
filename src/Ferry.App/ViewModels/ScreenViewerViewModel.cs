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

/// <summary>One entry in the viewer's source picker dropdown (monitors first, then an "App windows" section).</summary>
public sealed record SourceChoiceItem(string SourceId, string Label, bool IsHeader = false, bool IsWindow = false, int MonitorIndex = -1)
{
    public bool IsSelectable => !IsHeader;
    public double LabelOpacity => IsHeader ? 0.65 : 1.0;
    public override string ToString() => Label;
}

/// <summary>Where to connect: the site's host and screen port, its screen pin, its login to prefill the prompt, and
/// whether its sound was muted last time and at what level (0–200 %). <paramref name="SiteId"/> = whose last picture to keep.</summary>
public sealed record ScreenViewerTarget(string Title, string Host, int Port, string? Pin, string? User, string? Password, bool Muted = false,
    int Volume = 100, Guid? SiteId = null)
{
    /// <summary>A paired device's further addresses (null = not paired).</summary>
    public IReadOnlyList<string>? OtherHosts { get; init; }
}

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
    private readonly Action<int>? _saveVolume;
    private int _volumePending; // 1 = a level change not saved yet (Interlocked: the timer and closing both flush)
    private bool _volumeScheduled;
    private bool _ready;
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
    private DecodedFrame? _last; // what the window shows now
    private readonly Action<DecodedFrame>? _keepLast;
    private int _disposed;

    // Remote screen v2 + per-window capture: monitor/window picker and input control.
    private SourceChoiceItem[] _choiceItems = [new("monitor:all", "All monitors", MonitorIndex: -1)];
    private int _lastValidChoice;
    private bool _syncingChoice;
    private long? _lastSelectTicks;
    private string? _pendingSelectSourceId;
    private bool _selectScheduled;
    private ViewerInput? _input;
    private readonly HashSet<(int Vk, bool Extended)> _keysDown = []; // Enter and numpad Enter are different keys
    private readonly HashSet<MouseButton> _buttonsDown = [];
    private bool _pointerInside;
    private readonly bool _preferNormalizedGrid;
    private bool _gridInitialized;
    private NormalizedGridTile? _activeGridTile;
    public const int SelectDebounceMs = 500;

    public ScreenViewerViewModel(ScreenViewerTarget target, Func<string?, IScreenConnection> connect, Func<IScreenDecoder> createDecoder,
        IDialogService dialogs, IUiDispatcher ui, Action<string> savePin, TimeProvider? time = null,
        Action<bool>? saveMuted = null, Func<IAudioOutput>? createAudio = null, ILog? log = null, Action<int>? saveVolume = null,
        Action<DecodedFrame>? keepLast = null, bool preferNormalizedGrid = false)
    {
        _keepLast = keepLast;
        _preferNormalizedGrid = preferNormalizedGrid;
        _target = target;
        _connect = connect;
        _createDecoder = createDecoder;
        _dialogs = dialogs;
        _ui = ui;
        _savePin = savePin;
        _time = time ?? TimeProvider.System;
        _saveMuted = saveMuted;
        _saveVolume = saveVolume;
        _createAudio = createAudio;
        _log = log ?? NullLog.Instance;
        _audio = createAudio == null ? null : new ScreenAudio(_time);
        IsMuted = target.Muted;
        SoundLevel = SoundGain.Clamp(target.Volume);
        Title = $"{target.Title} — screen";
        _ready = true;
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

    public const int SaveVolumeDebounceMs = 1000;

    /// <summary>Sound level for this site, 0–200 %, remembered (saved once a drag settles, and on close). Independent
    /// of Mute: 0 % is quiet, not muted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoundLevelText))]
    public partial int SoundLevel { get; set; }

    public string SoundLevelText => $"Sound level {SoundLevel} %";

    partial void OnSoundLevelChanged(int value)
    {
        var level = SoundGain.Clamp(value);
        if (level != value) { SoundLevel = level; return; }
        if (_audio != null) _audio.LevelPercent = level;
        if (!_ready || _saveVolume == null) return;
        Volatile.Write(ref _volumePending, 1);
        if (_volumeScheduled) return; // the scheduled save picks up the latest level
        _volumeScheduled = true;
        _ = Task.Delay(TimeSpan.FromMilliseconds(SaveVolumeDebounceMs), _time, _life.Token).ContinueWith(_ => _ui.Post(() =>
        {
            _volumeScheduled = false;
            FlushVolume();
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    [RelayCommand]
    private void ResetSoundLevel() => SoundLevel = SoundGain.Default;

    private void FlushVolume()
    {
        if (Interlocked.Exchange(ref _volumePending, 0) == 1) _saveVolume?.Invoke(SoundLevel);
    }

    /// <summary>A decoded picture for the window, raised on the UI thread (only the newest if the UI falls behind).</summary>
    public event Action<DecodedFrame>? FrameReady;

    /// <summary>Disconnect was pressed: the window should close.</summary>
    public event Action? CloseRequested;

    public bool IsStreaming => State == ViewerState.Streaming;

    /// <summary>"All monitors", physical monitors, and (when offered) an "App windows" section.</summary>
    [ObservableProperty] public partial IReadOnlyList<string> MonitorNames { get; private set; } = ["All monitors"];

    /// <summary>Structured picker items for Avalonia ComboBox templates (supports grouped "App windows" header and ellipsis).</summary>
    [ObservableProperty] public partial IReadOnlyList<SourceChoiceItem> SourceChoices { get; private set; } = [new("monitor:all", "All monitors", MonitorIndex: -1)];

    /// <summary>Index in <see cref="SourceChoices"/> / <see cref="MonitorNames"/> (0 = all monitors). Changing it asks the host.</summary>
    [ObservableProperty] public partial int SelectedMonitorChoice { get; set; }

    /// <summary>The host lets this viewer pick a monitor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReturnToAllMonitors))]
    public partial bool HasMonitorPicker { get; private set; }

    /// <summary>The latest monitor list metadata from the host (null when not offered).</summary>
    public MonitorList? CurrentMonitorList { get; private set; }

    /// <summary>Normalized grid mode is active for All monitors.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutToggleText))]
    public partial bool IsNormalizedGrid { get; set; }

    /// <summary>True when All monitors is active with 2+ monitors and virtual-desktop bounds metadata.</summary>
    [ObservableProperty] public partial bool CanUseNormalizedGrid { get; private set; }

    public string LayoutToggleText => IsNormalizedGrid ? "True layout" : "Normalized grid";
    public bool CanReturnToAllMonitors => HasMonitorPicker && SelectedMonitorChoice != 0;

    /// <summary>Clockwise rotation applied to the viewer picture on PC (0, 90, 180, 270).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotationText))]
    public partial int RotationDegrees { get; set; }

    public string RotationText => RotationDegrees == 0 ? "Rotate" : $"Rotate {RotationDegrees}°";

    public event Action? MonitorsLayoutChanged;

    [RelayCommand]
    private void ToggleNormalizedGrid()
    {
        if (CanUseNormalizedGrid) IsNormalizedGrid = !IsNormalizedGrid;
    }

    [RelayCommand]
    private void ReturnToAllMonitors()
    {
        if (HasMonitorPicker) SelectedMonitorChoice = 0;
    }

    [RelayCommand]
    private void Rotate() => RotationDegrees = (RotationDegrees + 90) % 360;

    public void FocusMonitor(int monitorIndex)
    {
        if (!HasMonitorPicker) return;
        var idx = Array.FindIndex(_choiceItems, c => !c.IsHeader && !c.IsWindow && c.MonitorIndex == monitorIndex);
        if (idx > 0) SelectedMonitorChoice = idx;
    }

    /// <summary>The host allows control for this session.</summary>
    [ObservableProperty] public partial bool IsControlAllowed { get; private set; }

    /// <summary>"Control on — …" while allowed; why it stopped afterwards; empty when control never came up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasControlText))]
    public partial string ControlText { get; private set; } = "";

    public bool HasControlText => ControlText.Length > 0;

    public const string ControlOnText = "Control on — point into the picture to use the host's mouse and keyboard";

    /// <summary>Size of the last picture shown (pointer positions are mapped onto it).</summary>
    public int PictureWidth { get; private set; }
    public int PictureHeight { get; private set; }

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
        connection.MonitorsChanged += list => _ui.Post(() => ShowMonitors(list));
        connection.ControlChanged += state => _ui.Post(() => ShowControl(state));
        if (connection.Monitors is { } first) ShowMonitors(first); // arrived before the events were hooked up
        if (connection.ControlAllowed) ShowControl(new ControlState(true, null));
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
        connection.ConfigChanged += config =>
        {
            floor.Reset(); // new stream timing after a monitor switch
            _audio?.Reset();
            // Map input to the new picture's shape now, not when its first frame is shown (a click in between
            // would land on the wrong spot of the new monitor).
            if (config.Width > 0 && config.Height > 0) _ui.Post(() => (PictureWidth, PictureHeight) = (config.Width, config.Height));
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
        (PictureWidth, PictureHeight) = (frame.Width, frame.Height);
        _audio?.OnVideoShown(frame.PtsMs, _audio.Now);
        if (_keepLast != null) _last = frame;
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

    // ---- monitor & app-window picker ----

    private void ShowMonitors(MonitorList list)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // The host is not trusted to send a sane list: no list, null entries, too many.
        var monitors = (list.Monitors ?? []).Where(m => m != null).Take(ScreenProtocol.MaxMonitors).ToArray();
        var windows = (list.Sources ?? [])
            .Where(s => s is { Kind: CaptureSourceKind.Window, WindowHandle: > 0 } && !string.IsNullOrWhiteSpace(s.Title))
            .Take(ScreenProtocol.MaxWindows)
            .ToArray();
        var choose = list.CanChoose && (monitors.Length > 0 || windows.Length > 0);
        CurrentMonitorList = list;

        var items = new List<SourceChoiceItem>
        {
            new("monitor:all", "All monitors", MonitorIndex: -1),
        };
        foreach (var m in monitors)
            items.Add(new($"monitor:{m.Index}", m.Name ?? $"Monitor {m.Index + 1}", MonitorIndex: m.Index));
        if (windows.Length > 0)
        {
            items.Add(new("", "App windows", IsHeader: true));
            foreach (var w in windows)
            {
                var label = string.IsNullOrWhiteSpace(w.AppName) || w.Title.Contains(w.AppName, StringComparison.OrdinalIgnoreCase)
                    ? w.Title
                    : $"{w.AppName} — {w.Title}";
                items.Add(new(string.IsNullOrWhiteSpace(w.Id) ? $"window:{w.WindowHandle}" : w.Id, label, IsWindow: true));
            }
        }

        _choiceItems = [.. items];
        var selectedIdx = 0;
        if (!string.IsNullOrWhiteSpace(list.SelectedSourceId))
        {
            var byId = Array.FindIndex(_choiceItems, c => !c.IsHeader && string.Equals(c.SourceId, list.SelectedSourceId, StringComparison.OrdinalIgnoreCase));
            if (byId >= 0) selectedIdx = byId;
        }
        else
        {
            var byMon = Array.FindIndex(_choiceItems, c => !c.IsHeader && !c.IsWindow && c.MonitorIndex == list.Selected);
            if (byMon >= 0) selectedIdx = byMon;
        }

        _syncingChoice = true;
        try
        {
            SourceChoices = _choiceItems;
            MonitorNames = [.. _choiceItems.Select(c => c.Label)];
            SelectedMonitorChoice = selectedIdx;
            _lastValidChoice = selectedIdx;
        }
        finally { _syncingChoice = false; }
        HasMonitorPicker = choose;
        var showingAllMonitors = selectedIdx == 0 && list.Selected == -1
            && (string.IsNullOrWhiteSpace(list.SelectedSourceId) || string.Equals(list.SelectedSourceId, "monitor:all", StringComparison.OrdinalIgnoreCase));
        CanUseNormalizedGrid = showingAllMonitors && list.FrameWidth > 0 && list.FrameHeight > 0 && monitors.Length > 1;
        if (CanUseNormalizedGrid && !_gridInitialized && _preferNormalizedGrid)
        {
            IsNormalizedGrid = true;
            _gridInitialized = true;
        }
        OnPropertyChanged(nameof(CanReturnToAllMonitors));
        MonitorsLayoutChanged?.Invoke();
    }

    partial void OnSelectedMonitorChoiceChanged(int value)
    {
        OnPropertyChanged(nameof(CanReturnToAllMonitors));
        if (_syncingChoice || value < 0 || value >= _choiceItems.Length || _connection is null) return;
        var item = _choiceItems[value];
        if (item.IsHeader)
        {
            // Section header ("App windows") is non-selectable: bounce back to the last valid source.
            _syncingChoice = true;
            try { SelectedMonitorChoice = _lastValidChoice; }
            finally { _syncingChoice = false; }
            return;
        }
        _lastValidChoice = value;
        _pendingSelectSourceId = item.SourceId;
        if (_selectScheduled) return; // the scheduled send picks up the latest choice
        var wait = _lastSelectTicks is { } last ? SelectDebounceMs - (long)_time.GetElapsedTime(last).TotalMilliseconds : 0;
        if (wait <= 0) SendSelect();
        else
        {
            _selectScheduled = true;
            _ = Task.Delay(TimeSpan.FromMilliseconds(wait), _time, _life.Token).ContinueWith(_ => _ui.Post(() =>
            {
                _selectScheduled = false;
                SendSelect();
            }), TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    private void SendSelect()
    {
        if (_pendingSelectSourceId is not { Length: > 0 } sourceId || _connection is not { } c) return;
        _pendingSelectSourceId = null;
        _lastSelectTicks = _time.GetTimestamp();
        _ = c.SelectSourceAsync(sourceId, _life.Token).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    // ---- input control ----

    private void ShowControl(ControlState state)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _keysDown.Clear();
        _buttonsDown.Clear();
        if (state.Allowed && _connection is { } c)
        {
            _input ??= new ViewerInput((m, ct) => c.SendInputAsync(m, ct));
            IsControlAllowed = true;
            ControlText = ControlOnText;
            return;
        }
        IsControlAllowed = false;
        var input = _input;
        _input = null;
        input?.Clear();
        if (input != null) _ = input.DisposeAsync().AsTask();
        ControlText = ExplainControlStop(state.Reason);
    }

    private static string ExplainControlStop(string? reason) => reason switch
    {
        null or "" => "Control stopped.",
        "stopped by host" => "The host stopped control.",
        "stop hotkey" => "The host pressed Ctrl+Alt+F12: control stopped.",
        "host screen locked" => "The host's screen locked: control stopped (the host must allow it again).",
        "too much input" => "Control stopped: too much input at once.",
        _ => $"Control stopped: {reason}.",
    };

    /// <summary>A pointer event over the picture box (<paramref name="x"/>, <paramref name="y"/> inside a box of
    /// <paramref name="boxW"/>×<paramref name="boxH"/> where the picture is shown aspect-fit). True when it was sent.</summary>
    public bool PointerInput(PointerAction action, double x, double y, double boxW, double boxH,
        MouseButton button = MouseButton.Left, int delta = 0)
    {
        if (!IsControlAllowed || _input is not { } input) return false;

        if (IsNormalizedGrid && CanUseNormalizedGrid
            && NormalizedGridLayout.Compute(CurrentMonitorList, boxW, boxH, PictureWidth, PictureHeight) is { } grid)
        {
            var hit = grid.ToPicture(x, y);
            switch (action)
            {
                case PointerAction.Move:
                    if (_buttonsDown.Count > 0 && _activeGridTile != null)
                    {
                        var (cx, cy) = grid.ToPictureClamped(x, y, _activeGridTile);
                        input.Move(cx, cy);
                        return true;
                    }
                    if (hit is not { } p)
                    {
                        PointerLeft();
                        return false;
                    }
                    _pointerInside = true;
                    input.Move(p.X, p.Y);
                    return true;
                case PointerAction.Down:
                    if (hit is not { } d) return false;
                    _pointerInside = true;
                    _activeGridTile = d.Tile;
                    _buttonsDown.Add(button);
                    input.Post(new Pointer(PointerAction.Down, d.X, d.Y, button, 0));
                    return true;
                case PointerAction.Up:
                    if (!_buttonsDown.Remove(button)) return false;
                    var (ux, uy) = _activeGridTile != null
                        ? grid.ToPictureClamped(x, y, _activeGridTile)
                        : hit is { } u ? (u.X, u.Y) : (0, 0);
                    if (_buttonsDown.Count == 0) _activeGridTile = null;
                    input.Post(new Pointer(PointerAction.Up, ux, uy, button, 0));
                    return true;
                default:
                    if (hit is not { } wpt || delta == 0) return false;
                    input.Post(new Pointer(action, wpt.X, wpt.Y, button, delta));
                    return true;
            }
        }

        var (effW, effH) = RotationDegrees is 90 or 270 ? (PictureHeight, PictureWidth) : (PictureWidth, PictureHeight);
        var inside = ViewportMap.ToPicture(x, y, boxW, boxH, effW, effH);
        (int X, int Y) Unrotate(int rx, int ry) => RotationDegrees switch
        {
            90 => (ry, ScreenProtocol.MaxCoordinate - rx),
            180 => (ScreenProtocol.MaxCoordinate - rx, ScreenProtocol.MaxCoordinate - ry),
            270 => (ScreenProtocol.MaxCoordinate - ry, rx),
            _ => (rx, ry),
        };
        switch (action)
        {
            case PointerAction.Move:
                if (_buttonsDown.Count > 0)
                {
                    var (cx, cy) = ViewportMap.ToPictureClamped(x, y, boxW, boxH, effW, effH);
                    var (ux, uy) = Unrotate(cx, cy);
                    input.Move(ux, uy);
                    return true;
                }
                if (inside is not { } p)
                {
                    PointerLeft();
                    return false;
                }
                _pointerInside = true;
                var (mx, my) = Unrotate(p.X, p.Y);
                input.Move(mx, my);
                return true;
            case PointerAction.Down:
                if (inside is not { } d) return false;
                _pointerInside = true;
                _buttonsDown.Add(button);
                var (dx, dy) = Unrotate(d.X, d.Y);
                input.Post(new Pointer(PointerAction.Down, dx, dy, button, 0));
                return true;
            case PointerAction.Up:
                if (!_buttonsDown.Remove(button)) return false;
                var (upx, upy) = ViewportMap.ToPictureClamped(x, y, boxW, boxH, effW, effH);
                var (rux, ruy) = Unrotate(upx, upy);
                input.Post(new Pointer(PointerAction.Up, rux, ruy, button, 0));
                return true;
            default: // wheels
                if (inside is not { } wpt || delta == 0) return false;
                var (wx, wy) = Unrotate(wpt.X, wpt.Y);
                input.Post(new Pointer(action, wx, wy, button, delta));
                return true;
        }
    }

    /// <summary>A key while the window is active. Sent (true) only while control is on and the pointer is over the
    /// picture (or a button is held); otherwise the key stays with this PC.</summary>
    public bool KeyInput(int vk, bool extended, bool down)
    {
        if (!IsControlAllowed || _input is not { } input) return false;
        if (!_pointerInside && _buttonsDown.Count == 0) return false;
        if (down) _keysDown.Add((vk, extended));
        else _keysDown.Remove((vk, extended));
        input.Post(new Ferry.Screen.Protocol.Key(vk, 0, down, extended));
        return true;
    }

    /// <summary>The pointer left the picture: keys held on the host are lifted (no stuck Ctrl).</summary>
    public void PointerLeft()
    {
        _pointerInside = false;
        if (_buttonsDown.Count > 0 || _keysDown.Count == 0) return;
        _keysDown.Clear();
        _input?.ReleaseAll();
    }

    /// <summary>The window lost focus: lift everything held on the host. Control stays on.</summary>
    public void FocusLost()
    {
        _pointerInside = false;
        _keysDown.Clear();
        _buttonsDown.Clear();
        if (IsControlAllowed) _input?.ReleaseAll();
    }

    /// <summary>Says goodbye to the host (Bye) and releases the decoder. Safe to call more than once.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (Interlocked.Exchange(ref _last, null) is { } last) _keepLast?.Invoke(last);
        FlushVolume(); // a level changed inside the debounce is still saved, once
        if (_input is { } input)
        {
            _input = null;
            await input.DisposeAsync();
        }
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
