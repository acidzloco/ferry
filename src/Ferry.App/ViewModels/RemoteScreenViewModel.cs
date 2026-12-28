using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ferry.App.Services;
using Ferry.Core.Server;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;

namespace Ferry.App.ViewModels;

public sealed record ModeOption(ScreenMode Mode, string Title, string Description);

/// <summary>
/// The Remote screen page (host side): who may ask to view this PC's screen, the share code, allowed devices and
/// the live session. Nothing listens while the mode is Off; nothing is captured until the host allows a viewer.
/// </summary>
public sealed partial class RemoteScreenViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxActivity = 200;

    private readonly AppPaths _paths;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly UserStore _users;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly ILog _log;
    private readonly Func<IScreenSource>? _sourceFactory;
    private readonly Func<IAudioSource>? _audioSource;
    private readonly Func<IReadOnlyList<Ferry.Screen.Protocol.MonitorEntry>>? _monitorEntries;
    private readonly Func<IReadOnlyList<Ferry.Screen.Protocol.CaptureSource>>? _windowSources;
    private readonly Func<IInputInjector>? _inputInjector;
    private readonly IHostInputGuard? _inputGuard;
    private bool _syncingControl;
    private readonly NetworkTrust? _trust;
    private readonly TimeProvider _time;
    private readonly ITicker? _ticker;
    private readonly ShareCodes _codes;
    private readonly AllowedDevices _allowed;
    private readonly SemaphoreSlim _apply = new(1, 1);
    private readonly bool _loading;
    private ScreenServer? _server;
    private ScreenServerOptions? _options;
    private X509Certificate2? _certificate;

    public RemoteScreenViewModel(AppPaths paths, Func<AppSettings> settings, Action<AppSettings> save, UserStore users,
        IUiDispatcher ui, IDialogService dialogs, ILog log, Func<IScreenSource>? sourceFactory,
        Func<IReadOnlyList<string>>? monitors = null, NetworkTrust? trust = null, ITicker? ticker = null, TimeProvider? time = null,
        Func<IAudioSource>? audioSource = null, Func<IReadOnlyList<Ferry.Screen.Protocol.MonitorEntry>>? monitorEntries = null,
        Func<IInputInjector>? inputInjector = null, IHostInputGuard? inputGuard = null,
        Func<IReadOnlyList<Ferry.Screen.Protocol.CaptureSource>>? windowSources = null)
    {
        _monitorEntries = monitorEntries;
        _windowSources = windowSources;
        _inputInjector = inputInjector;
        _inputGuard = inputGuard;
        _paths = paths;
        _settings = settings;
        _save = save;
        _users = users;
        _ui = ui;
        _dialogs = dialogs;
        _log = log;
        _sourceFactory = sourceFactory;
        _audioSource = audioSource;
        _trust = trust;
        _time = time ?? TimeProvider.System;
        _codes = new ShareCodes(_time);
        _allowed = new AllowedDevices(paths.ScreenDevices);
        _allowed.Changed += () => _ui.Post(ReloadDevices);

        IReadOnlyList<string> found = [];
        try { found = monitors?.Invoke() ?? []; }
        catch (Exception e) { log.Error("remote screen: could not list monitors", e); }
        MonitorChoices = ["All monitors", .. found];

        _loading = true;
        var s = settings().Screen;
        Mode = sourceFactory == null ? ScreenMode.Off : s.Mode;
        Port = s.Port;
        SelectedMonitor = s.MonitorIndex is { } i && i >= 0 && i + 1 < MonitorChoices.Count ? i + 1 : 0;
        ShareSound = s.ShareSound;
        SendFullSoundLevel = s.SendFullSoundLevel;
        ViewerMayChooseMonitor = s.ViewerMayChooseMonitor;
        AutoAllowControl = s.AutoAllowInput;
        _loading = false;
        ReloadDevices();
        RefreshStatus();

        _ticker = ticker;
        if (ticker != null) ticker.Tick += OnTick;
    }

    /// <summary>The devices that may view without asking; one list for this page, the listener and pairing.</summary>
    public AllowedDevices Allowed => _allowed;

    /// <summary>"Turn on" in Add device: paired devices view without a question, anyone else must be allowed.</summary>
    public Task StartForPairingAsync()
    {
        if (Mode == ScreenMode.Off) Mode = ScreenMode.OnlyAllowedDevices; // applies in the background...
        return Mode == ScreenMode.Off ? Task.CompletedTask : ApplyAsync(); // ...and this waits its turn behind it
    }

    /// <summary>Test aid: adjust the options before the listener starts (e.g. loopback, port 0).</summary>
    internal Action<ScreenServerOptions>? ConfigureOptions { get; set; }

    public IReadOnlyList<ModeOption> Modes { get; } =
    [
        new(ScreenMode.Off, "Off", "Nobody can ask to view this PC's screen."),
        new(ScreenMode.AskEveryTime, "Ask every time", "Each viewer signs in (Ferry user or share code) and you allow or deny it here."),
        new(ScreenMode.OnlyAllowedDevices, "Only my allowed devices", "Devices you chose to always allow connect without asking; anyone else must still be allowed here."),
    ];

    /// <summary>Whether this platform can capture its screen (Windows today).</summary>
    public bool IsSupported => _sourceFactory != null;

    public IReadOnlyList<string> MonitorChoices { get; }

    [ObservableProperty] public partial ScreenMode Mode { get; set; }
    [ObservableProperty] public partial int Port { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanViewerChooseMonitor))]
    public partial int SelectedMonitor { get; set; }

    /// <summary>"Viewer may choose monitor": saved. Only counts while this PC shares all monitors.</summary>
    [ObservableProperty] public partial bool ViewerMayChooseMonitor { get; set; }

    /// <summary>The setting can be used: the host shares all monitors (its own choice is the upper bound).</summary>
    public bool CanViewerChooseMonitor => SelectedMonitor == 0;

    /// <summary>The viewing device can be given control (it asked for it and this PC can inject input).</summary>
    [ObservableProperty] public partial bool CanAllowControl { get; private set; }

    /// <summary>"Allow control for this session": never saved, off again at the start of every session.</summary>
    [ObservableProperty] public partial bool AllowControl { get; set; }

    /// <summary>"Auto-allow control for allowed devices": saved; paired devices get control on reconnect.</summary>
    [ObservableProperty] public partial bool AutoAllowControl { get; set; }

    /// <summary>The viewing device controls the mouse and keyboard right now.</summary>
    [ObservableProperty] public partial bool IsControlled { get; private set; }

    /// <summary>With several viewers: one switch each, so control goes to the one the host means.</summary>
    public ObservableCollection<ViewerControlViewModel> Viewers { get; } = [];
    [ObservableProperty] public partial bool HasSeveralViewers { get; private set; }

    private void RefreshViewers()
    {
        var now = _server?.Viewers ?? [];
        for (var i = Viewers.Count - 1; i >= 0; i--) if (now.All(v => v.Session.Id != Viewers[i].Id)) Viewers.RemoveAt(i);
        foreach (var v in now)
        {
            var row = Viewers.FirstOrDefault(r => r.Id == v.Session.Id);
            if (row == null) Viewers.Add(row = new ViewerControlViewModel(v.Session, SetViewerControl));
            row.Show(v.CanControl, v.HasControl);
        }
        HasSeveralViewers = now.Count > 1 && now.Any(v => v.CanControl);
    }

    private void SetViewerControl(Guid session, bool allow)
    {
        _server?.SetControl(session, allow);
        RefreshSession(); // the switch goes back if it couldn't be given
    }

    public const string ControlHint = "Mouse and keyboard, for this session only. Ctrl+Alt+F12 on this PC stops it at once.";

    /// <summary>"Share sound (what this PC plays)": saved; a running session starts or stops its sound right away.</summary>
    [ObservableProperty] public partial bool ShareSound { get; set; }

    /// <summary>"Send at full level": ignore this PC's software volume slider when sharing sound. Off by default.</summary>
    [ObservableProperty] public partial bool SendFullSoundLevel { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewCodeCommand))]
    public partial bool IsListening { get; private set; }
    [ObservableProperty] public partial int ActualPort { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>The current share code (memory only: never saved or logged).</summary>
    [ObservableProperty] public partial string? ShareCode { get; private set; }
    [ObservableProperty] public partial string CodeTimeLeft { get; private set; } = "";

    [ObservableProperty] public partial bool IsSharing { get; internal set; }
    [ObservableProperty] public partial string SessionDevice { get; private set; } = "";
    /// <summary>"{device} is viewing your screen", plus " · with sound" while sound is being sent (page, banner, tray).</summary>
    [ObservableProperty] public partial string SessionText { get; private set; } = "";
    [ObservableProperty] public partial string SessionAddress { get; private set; } = "";
    [ObservableProperty] public partial string SessionSince { get; private set; } = "";
    [ObservableProperty] public partial string SessionStats { get; private set; } = "";

    public ObservableCollection<AllowedDevice> Devices { get; } = [];
    public ObservableCollection<string> Activity { get; } = [];

    /// <summary>The FTP server's port, shown next to this one so they are not mixed up.</summary>
    public int FtpPort => _settings().Server.Port;

    public ModeOption SelectedModeOption
    {
        get => Modes.First(m => m.Mode == Mode);
        set { if (value != null) Mode = value.Mode; }
    }

    partial void OnModeChanged(ScreenMode value)
    {
        OnPropertyChanged(nameof(SelectedModeOption));
        if (_loading) return;
        if (value != ScreenMode.Off && !IsSupported)
        {
            Mode = ScreenMode.Off; // re-enters this method (and clears Error) first
            Error = "Screen sharing isn't available on this device yet.";
            return;
        }
        Error = null;
        if (value == ScreenMode.Off) CancelCode(); // a code is useless (and shouldn't linger) while nobody can connect
        Save(s => s.Mode = value);
        _ = ApplyAsync();
    }

    partial void OnPortChanged(int value)
    {
        if (_loading) return;
        if (value is < 1 or > 65535)
        {
            Error = "Port must be between 1 and 65535";
            return;
        }
        Error = null;
        Save(s => s.Port = value);
        _ = ApplyAsync(portChanged: true);
    }

    partial void OnSelectedMonitorChanged(int value)
    {
        if (_loading) return;
        Save(s => s.MonitorIndex = value <= 0 ? null : value - 1);
        _server?.SetScope(Scope());
    }

    partial void OnShareSoundChanged(bool value)
    {
        if (_loading) return;
        Save(s => s.ShareSound = value);
        if (_options != null) _options.ShareSound = value; // the session checks it with every frame
    }

    partial void OnSendFullSoundLevelChanged(bool value)
    {
        if (_loading) return;
        Save(s => s.SendFullSoundLevel = value);
        if (_options != null) _options.SendFullSoundLevel = value;
    }

    partial void OnViewerMayChooseMonitorChanged(bool value)
    {
        if (_loading) return;
        Save(s => s.ViewerMayChooseMonitor = value);
        if (_options != null) _server?.SetViewerMayChooseMonitor(value);
    }

    partial void OnAutoAllowControlChanged(bool value)
    {
        if (_loading) return;
        Save(s => s.AutoAllowInput = value);
        if (_options != null) _options.AutoAllowControlForAllowedDevices = value;
    }

    partial void OnAllowControlChanged(bool value)
    {
        if (_syncingControl) return;
        var done = _server?.SetControl(value) ?? false;
        if (value && !done) SyncAllowControl(false); // nobody who can take control: the switch goes back off
        RefreshSession();
    }

    private void SyncAllowControl(bool value)
    {
        _syncingControl = true;
        try { AllowControl = value; }
        finally { _syncingControl = false; }
    }

    [RelayCommand]
    private void StopControl() => _server?.SetControl(false);

    private ScreenScope Scope() => SelectedMonitor <= 0 ? ScreenScope.AllMonitors : new ScreenScope(SelectedMonitor - 1);

    private void Save(Action<ScreenSettings> change)
    {
        var all = _settings();
        change(all.Screen);
        _save(all);
    }

    /// <summary>At app start: listen again if the saved mode says so.</summary>
    public Task StartAsync() => Mode != ScreenMode.Off ? ApplyAsync() : Task.CompletedTask;

    /// <summary>Brings the listener in line with Mode and Port (one change at a time).</summary>
    private async Task ApplyAsync(bool portChanged = false)
    {
        await _apply.WaitAsync();
        try
        {
            if (portChanged && _server is { IsListening: true } running)
            {
                await running.StopAsync();
                _options!.Port = Port;
                ConfigureOptions?.Invoke(_options);
            }
            else if (portChanged && _options != null)
            {
                _options.Port = Port;
                ConfigureOptions?.Invoke(_options);
            }

            if (Mode == ScreenMode.Off)
            {
                if (_server != null) await _server.ApplyModeAsync(ScreenMode.Off);
                return;
            }
            if (EnsureServer() is not { } server) return;
            await server.ApplyModeAsync(Mode);
        }
        catch (SocketException e)
        {
            Error = e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {Port} is in use by another program. Pick another port."
                : $"Remote screen could not start: {e.Message}";
            _log.Error("remote screen: could not listen", e);
        }
        finally
        {
            _apply.Release();
            _ui.Post(RefreshStatus);
        }
    }

    private ScreenServer? EnsureServer()
    {
        if (_server != null) return _server;
        try
        {
            _certificate ??= CertificateProvider.LoadOrCreate(_paths.Certificate);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            Error = $"Could not load the certificate ({_paths.Certificate}): {e.Message}. Delete that file to make a new one.";
            return null;
        }
        var s = _settings().Screen;
        _options = new ScreenServerOptions
        {
            Port = Port, Mode = Mode, Scope = Scope(), ShareSound = ShareSound, SendFullSoundLevel = SendFullSoundLevel,
            ViewerMayChooseMonitor = ViewerMayChooseMonitor, AutoAllowControlForAllowedDevices = AutoAllowControl,
            MaxBitrate = 12_000_000, MinBitrate = 4_000_000,
            MaxConcurrentViewers = Math.Clamp(s.MaxConcurrentViewers, 1, Ferry.Screen.Protocol.ScreenProtocol.MaxConcurrentViewers),
        };
        if (_trust != null) _options.Trust = _trust;
        ConfigureOptions?.Invoke(_options);
        var server = new ScreenServer(_options, _users, _certificate, _allowed, _codes, _sourceFactory!, new DialogApprover(_ui, _dialogs),
            audioFactory: _audioSource, monitors: _monitorEntries, inputFactory: _inputInjector, guard: _inputGuard, windows: _windowSources);
        server.ActiveChanged += () => _ui.Post(RefreshSession);
        server.Activity += message =>
        {
            _log.Info(message);
            _ui.Post(() => AddActivity(message));
        };
        _server = server;
        ServerChanged?.Invoke(server); // before it starts listening, so following features catch the first viewer
        return server;
    }

    /// <summary>The screen listener was made or stopped (null), so features that follow it (the Logbook) can hook its
    /// reports. Raised before the server starts listening.</summary>
    public event Action<ScreenServer?>? ServerChanged;

    private void RefreshStatus()
    {
        IsListening = _server?.IsListening == true;
        ActualPort = _server?.Port ?? 0;
        StatusText = !IsSupported ? "Not available on this device yet."
            : IsListening ? $"On — port {ActualPort}. Only this PC, your home network and Tailscale can ask."
            : "Off";
        RefreshSession();
    }

    private void RefreshSession()
    {
        var sessions = _server?.ActiveSessions ?? [];
        var active = sessions.Count > 0 ? sessions[0] : _server?.Active;
        SessionDevice = sessions.Count > 1 ? $"{sessions.Count} devices ({string.Join(", ", sessions.Select(s => s.Device))})" : active?.Device ?? "";
        RefreshViewers();
        CanAllowControl = active != null && !HasSeveralViewers && _server?.ActiveCanControl == true;
        IsControlled = active != null && _server?.ControlActive == true;
        if (AllowControl != IsControlled) SyncAllowControl(IsControlled);
        SessionText = active == null ? ""
            : IsControlled ? $"{string.Join(", ", Viewers.Where(v => v.HasControl).Select(v => v.Device))} {(Viewers.Count(v => v.HasControl) > 1 ? "are" : "is")} controlling your mouse and keyboard — Ctrl+Alt+F12 stops"
            : sessions.Count > 1 ? $"{sessions.Count} devices are viewing ({string.Join(", ", sessions.Select(s => s.Device))})" + (_server?.ActiveHasSound == true ? " · with sound" : "")
            : $"{active.Device} is viewing your screen" + (_server?.ActiveHasSound == true ? " · with sound" : "");
        SessionAddress = active?.Ip.ToString() ?? "";
        SessionSince = active?.SinceUtc.ToLocalTime().ToString("HH:mm:ss") ?? "";
        SessionStats = _server?.Stats is { } st ? $"{st.Bitrate / 1e6:F1} Mbit/s · {st.Sent} frames · {st.Dropped} skipped" : "";
        IsSharing = active != null; // last: whoever sees it change finds the rest up to date
    }

    private void OnTick()
    {
        RefreshCode();
        if (IsSharing || _server?.Active != null) RefreshSession();
    }

    [RelayCommand(CanExecute = nameof(IsListening))]
    private void NewCode()
    {
        if (!IsListening) return;
        ShareCode = _codes.Issue();
        RefreshCode();
    }

    [RelayCommand]
    private void CancelCode()
    {
        _codes.Revoke();
        RefreshCode();
    }

    private void RefreshCode()
    {
        if (_codes.ExpiresAt is not { } expires)
        {
            ShareCode = null;
            CodeTimeLeft = "";
            return;
        }
        var seconds = Math.Max(0, (int)Math.Ceiling((expires - _time.GetUtcNow()).TotalSeconds));
        CodeTimeLeft = $"{seconds / 60}:{seconds % 60:D2}";
    }

    [RelayCommand]
    private void StopSharing() => _server?.StopSharing();

    [RelayCommand]
    private async Task RenameDeviceAsync(AllowedDevice? device)
    {
        if (device == null) return;
        var name = await _dialogs.PromptAsync("Rename device", device.Name);
        if (!string.IsNullOrWhiteSpace(name)) _allowed.Rename(device.Id, name);
    }

    [RelayCommand]
    private async Task RevokeDeviceAsync(AllowedDevice? device)
    {
        if (device == null) return;
        if (!await _dialogs.ConfirmAsync("Remove device",
                $"Remove \"{device.Name}\"? It will have to be allowed again (or use a share code) next time, and it is disconnected now if it is viewing."))
            return;
        _allowed.Revoke(device.Id);
    }

    private void ReloadDevices()
    {
        Devices.Clear();
        foreach (var d in _allowed.Devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)) Devices.Add(d);
    }

    private void AddActivity(string message)
    {
        Activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Activity.Count > MaxActivity) Activity.RemoveAt(Activity.Count - 1);
    }

    /// <summary>Windows is signing out: stop listening without awaiting on this thread.</summary>
    public void StopNow(TimeSpan wait)
    {
        if (_server is not { } server) return;
        Task.Run(server.StopAsync).Wait(wait);
        ServerChanged?.Invoke(null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_ticker != null) _ticker.Tick -= OnTick;
        if (_server != null)
        {
            await _server.StopAsync();
            ServerChanged?.Invoke(null);
        }
    }

    /// <summary>Asks on the UI thread; a host that doesn't answer (or switches off) denies.</summary>
    private sealed class DialogApprover(IUiDispatcher ui, IDialogService dialogs) : IScreenApprover
    {
        public Task<Approval> AskAsync(ScreenApprovalRequest request, CancellationToken ct)
        {
            var answer = new TaskCompletionSource<Approval>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ct.Register(() => answer.TrySetResult(Approval.Deny));
            ui.Post(async () =>
            {
                try { answer.TrySetResult(await dialogs.ApproveScreenAsync(request, ct)); }
                catch (Exception) { answer.TrySetResult(Approval.Deny); }
                finally { registration.Dispose(); }
            });
            return answer.Task;
        }
    }
}
