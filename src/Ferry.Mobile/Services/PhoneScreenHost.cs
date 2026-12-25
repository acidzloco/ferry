using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.App.Services;
using Ferry.Core.Server;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;

namespace Ferry.Mobile.Services;

/// <summary>
/// Shares this phone's SCREEN with a PC running Ferry (Phase 1: view only — no sound, no control). Reuses the Ferry
/// remote-screen server and protocol unchanged (docs/superpowers/specs/2026-12-22-phone-screen-host-design.md): TLS with
/// the phone's certificate, the phone-host account for password sign-in, allowed devices by key, an approval sheet on the
/// phone for every viewer, and a screen source from the system's MediaProjection consent (which the owner must accept
/// each time). Off by default; nothing captures before Start.
/// </summary>
public sealed class PhoneScreenHost
{
    public const int DefaultPort = 2122;

    private readonly IPlatform _platform;
    private readonly AppPaths _paths;
    private readonly ILog _log;
    private readonly IUiDispatcher _ui;
    private readonly MobileDialogService _dialogs;
    private readonly TimeProvider _time;
    private readonly int _port;
    private readonly Lock _gate = new();
    private ScreenServer? _server;
    private X509Certificate2? _certificate;
    private SystemAdapterLookup? _adapters;
    private NetworkTrust? _trust;
    private readonly AllowedDevices _allowed;
    private readonly UserStore _users;

    public PhoneScreenHost(IPlatform platform, AppPaths paths, ILog log, IUiDispatcher ui, MobileDialogService dialogs,
        UserStore users, AllowedDevices allowed,
        TimeProvider? time = null, int port = DefaultPort)
    {
        _platform = platform;
        _paths = paths;
        _log = log;
        _ui = ui;
        _dialogs = dialogs;
        _users = users;
        _allowed = allowed;
        _time = time ?? TimeProvider.System;
        _port = port;
    }

    public bool IsRunning
    {
        get { lock (_gate) return _server != null; }
    }

    /// <summary>Why the last start failed, or null.</summary>
    public string? Error { get; private set; }

    public int Port { get; private set; }

    private IDisposable? _rotation;
    private IDisposable? _stoppedWatch;

    /// <summary>The viewer name while someone watches, or null.</summary>
    public string? Viewer { get; private set; }

    /// <summary>True while a viewer is connected that asked for control and the phone's AccessibilityService is on.</summary>
    public bool CanAllowControl
    {
        get { lock (_gate) return _server?.ActiveCanControl == true && _platform.CanControlScreen; }
    }

    /// <summary>True while the current viewer has remote control of this phone.</summary>
    public bool ControlActive
    {
        get { lock (_gate) return _server?.ControlActive == true; }
    }

    /// <summary>Allows or stops remote control for the current session only (always off for the next session).</summary>
    public bool SetControl(bool allow)
    {
        ScreenServer? server;
        lock (_gate) server = _server;
        if (server == null) return false;
        if (allow && !_platform.CanControlScreen) return false;
        var ok = server.SetControl(allow);
        Changed?.Invoke();
        return ok;
    }

    /// <summary>Started, stopped, a viewer came or went, or an error was set (any thread).</summary>
    public event Action? Changed;

    /// <summary>Starts sharing: asks the system for capture consent, then serves the existing remote-screen protocol.</summary>
    public async Task<bool> StartAsync()
    {
        lock (_gate)
        {
            if (_server != null) return true;
        }
        Error = null;
        if (!_platform.CanShareScreen)
        {
            Fail("This phone can't share its screen.");
            return false;
        }
        if (_users.Users.Count == 0 && _allowed.Devices.Count == 0)
        {
            Fail("Make the share account first: Settings > Share from this phone (user + password), then start sharing the screen.");
            return false;
        }
        Func<IScreenSource>? source;
        try
        {
            source = await _platform.RequestScreenCaptureAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Fail("Screen capture could not start: " + e.Message);
            return false;
        }
        if (source == null)
        {
            Fail("Screen sharing needs the phone's \"Start recording or casting\" prompt — accept it to share.");
            return false;
        }
        try
        {
            _certificate ??= CertificateProvider.LoadOrCreate(_paths.Certificate);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Fail("Could not load the phone's certificate: " + e.Message);
            return false;
        }
        _trust ??= new NetworkTrust(_adapters ??= new SystemAdapterLookup(null));
        // Phase 2 sound: the phone's app audio (AudioPlaybackCapture, never the microphone) in the existing wire
        // format; offered only when the platform has a source (audio permission granted on this capture).
        var audioFactory = _platform.AudioSourceFactory(m => _log.Info("screen audio: " + m));
        // Phase 3 control: AccessibilityService input injection; always off by default per session until the owner
        // explicitly turns on "Allow control for this session".
        var inputFactory = _platform.InputInjectorFactory(m => _log.Info("screen control: " + m));
        var options = new ScreenServerOptions
        {
            Port = _port,
            Mode = ScreenMode.AskEveryTime,
            Trust = _trust,
            SendAudio = audioFactory != null,
            ShareSound = audioFactory != null,
            SendMonitors = false,
            SendPaused = true,
            SendControl = inputFactory != null,
            AutoAllowControlForAllowedDevices = false,
            MaxBitrate = 10_000_000, // LAN Wi-Fi headroom so full-screen panning (1120x2450) stays crisp; AdaptiveRate steps down if congested
            MinBitrate = 3_000_000, // and a collapse to 1 Mbit/s made the phone encoder drop to a few fps (blocky, frozen)
        };
        // One viewer at a time on a phone: the newest request replaces nothing — ScreenServer refuses a second session.
        var server = new ScreenServer(options, _users, _certificate, _allowed, new ShareCodes(_time), source,
            new SheetApprover(_ui, _dialogs), throttle: null, time: _time, audioFactory: audioFactory, monitors: null,
            inputFactory: inputFactory, guard: null);
        server.Activity += m => _log.Info("screen: " + m);
        server.ActiveChanged += () => _ui.Post(RefreshViewer);
        try
        {
            await server.StartAsync(CancellationToken.None);
        }
        catch (SocketException e)
        {
            try { await server.StopAsync(); } catch (Exception x) when (x is SocketException or ObjectDisposedException) { }
            _platform.EndScreenCapture();
            Fail(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {_port} is in use on the phone by another app."
                : "The screen server could not start (" + e.SocketErrorCode + ").");
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Error("screen host: server start failed", e);
            try { await server.StopAsync(); } catch (Exception x) when (x is SocketException or ObjectDisposedException) { }
            _platform.EndScreenCapture();
            Fail("The screen server could not start: " + e.Message);
            return false;
        }
        lock (_gate) _server = server;
        Port = server.Port;
        Viewer = server.Active?.Device;
        Error = null;
        // Rotating the phone restarts the capture: the session sends the viewer a new VideoConfig (new dimensions).
        _rotation = _platform.WatchDisplayRotation(() =>
        {
            _log.Info("screen host: the display changed its shape");
            _ = Task.Run(() => // stopping an encoder takes a moment: not on the UI thread
            {
                try { server.RestartCapture(); }
                catch (Exception e) { _log.Error("screen host: the capture was not restarted", e); }
            });
        });
        _stoppedWatch = _platform.WatchScreenCaptureStopped(() => _ui.Post(() =>
        {
            if (IsRunning) _ = StopAfterSystemStopAsync();
        }));
        Changed?.Invoke();
        return true;
    }

    public async Task StopAsync()
    {
        ScreenServer? server;
        lock (_gate)
        {
            server = _server;
            _server = null;
        }
        _rotation?.Dispose();
        _rotation = null;
        _stoppedWatch?.Dispose();
        _stoppedWatch = null;
        if (server == null) return;
        try { await server.StopAsync(); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        _platform.EndScreenCapture(); // the projection + its foreground service end with the sharing
        Viewer = null;
        Changed?.Invoke();
    }

    private async Task StopAfterSystemStopAsync()
    {
        await StopAsync();
        Error = "The phone's screen capture ended (the system stopped it - rotation on this phone, a screen lock, or the stop button). Start sharing again.";
        Changed?.Invoke();
    }

    private void RefreshViewer()
    {
        ScreenServer? server;
        lock (_gate) server = _server;
        Viewer = server?.Active?.Device;
        Changed?.Invoke();
    }

    private void Fail(string why)
    {
        Error = why;
        _log.Info("screen host: " + why);
        Changed?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(StopAsync());
    }

    /// <summary>The approval sheet: a viewer that gets no answer (timeout, sheet closed) is denied.</summary>
    private sealed class SheetApprover(IUiDispatcher ui, MobileDialogService dialogs) : IScreenApprover
    {
        public Task<Approval> AskAsync(ScreenApprovalRequest request, CancellationToken ct)
        {
            var answer = new TaskCompletionSource<Approval>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ct.Register(() => answer.TrySetResult(Approval.Deny));
            ui.Post(async () =>
            {
                try
                {
                    if (answer.Task.IsCompleted) return; // timed out or the host stopped before the sheet opened
                    var shown = dialogs.ShowSheetAsync(new ViewModels.ScreenApprovalSheet(request));
                    using var cancel = ct.Register(() => dialogs.CancelTop());
                    answer.TrySetResult(await shown);
                }
                catch (Exception)
                {
                    answer.TrySetResult(Approval.Deny);
                }
                finally
                {
                    registration.Dispose();
                }
            });
            return answer.Task;
        }
    }
}
