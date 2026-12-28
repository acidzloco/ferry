using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core;
using Ferry.Core.Server;
using Ferry.Screen.Auth;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Host;

/// <summary>
/// The host side of remote screen. Order per connection: trusted network → pending cap → TLS → Hello → busy? → login
/// (password, share code or paired key, always with proof of the device key) → the single slot is claimed → host user's
/// approval → only then capture starts. Until sign-in a peer only reads the message types it may send.
/// </summary>
public sealed class ScreenServer
{
    private readonly ScreenServerOptions _options;
    private readonly UserStore _users;
    private readonly X509Certificate2 _certificate;
    private readonly string _fingerprint;
    private readonly AllowedDevices _allowed;
    private readonly ShareCodes _codes;
    private readonly IScreenApprover _approver;
    private readonly LoginThrottle _throttle;
    /// <summary>The session clock that stamps the wire timeline (video and sound). Injected in tests.</summary>
    /// <summary>How long the picture must be missing before sound pauses with it: longer than an encoder hiccup (a busy
    /// GPU can skip a frame or two), shorter than a real capture loss.</summary>
    public static readonly TimeSpan SoundPauseGrace = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _time;
    private readonly Func<IAudioSource>? _audioFactory;
    private readonly Func<IReadOnlyList<MonitorEntry>>? _monitors;
    private readonly Func<IReadOnlyList<CaptureSource>>? _windows;
    private readonly Func<IInputInjector>? _inputFactory;
    private readonly IHostInputGuard? _guard;
    private readonly SharedSourcePool _sources;
    private readonly Lock _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _listening;
    private readonly List<Session> _sessions = []; // active viewer slots (1..MaxConcurrentViewers)
    private readonly Dictionary<IPAddress, int> _pending = [];
    private int _pendingTotal;
    private int _trustErrorLogged;

    public ScreenServer(ScreenServerOptions options, UserStore users, X509Certificate2 certificate, AllowedDevices allowed,
        ShareCodes codes, Func<IScreenSource> sourceFactory, IScreenApprover approver, LoginThrottle? throttle = null,
        TimeProvider? time = null, Func<IAudioSource>? audioFactory = null,
        Func<IReadOnlyList<MonitorEntry>>? monitors = null, Func<IInputInjector>? inputFactory = null, IHostInputGuard? guard = null,
        Func<IReadOnlyList<CaptureSource>>? windows = null)
    {
        _audioFactory = audioFactory;
        _monitors = monitors;
        _windows = windows;
        _inputFactory = inputFactory;
        _guard = guard;
        if (guard != null)
        {
            guard.StopRequested += () => { foreach (var s in SnapshotSessions()) s.StopControl("stop hotkey"); };
            guard.LocalMouse += () => { foreach (var s in SnapshotSessions()) s.HostMouseMoved(); };
        }
        _time = time ?? TimeProvider.System;
        _options = options;
        _users = users;
        _certificate = certificate;
        _fingerprint = ChannelBinding.HostFingerprint(certificate);
        _allowed = allowed;
        _codes = codes;
        _sources = new SharedSourcePool(sourceFactory, _time);
        _approver = approver;
        _throttle = throttle ?? new LoginThrottle();
        _allowed.Revoked += OnRevoked;
    }

    public event Action? ActiveChanged;
    public event Action<string>? Activity;

    private readonly EventPump<ScreenEvent> _viewerReports = new();

    /// <summary>Viewers joining and leaving the screen, control starting and stopping (with the reason), and
    /// viewers refused (see <see cref="ScreenEvent"/>). Delivered on a background loop: reports only, so a slow
    /// or throwing listener never holds up or breaks a session.</summary>
    public event Action<ScreenEvent>? ViewerEvent;

    internal void Reported(ScreenEvent report) => _viewerReports.Publish(report, ViewerEvent);

    public ScreenMode Mode => _options.Mode;
    public bool IsListening => _listener != null;
    /// <summary>The bound port (0 when not listening).</summary>
    public int Port { get; private set; }

    /// <summary>The first streaming session, if any (sessions still logging in or awaiting approval are not "active").</summary>
    public ScreenSessionInfo? Active { get { lock (_gate) return _sessions.FirstOrDefault(s => s.Streamed)?.Info; } }

    /// <summary>All currently streaming sessions (up to <see cref="ScreenServerOptions.MaxConcurrentViewers"/>).</summary>
    public IReadOnlyList<ScreenSessionInfo> ActiveSessions { get { lock (_gate) return [.. _sessions.Where(s => s.Streamed).Select(s => s.Info!)]; } }

    /// <summary>Number of currently active shared capture/encoder sessions (keyed by SourceId).</summary>
    public int ActiveSourceCount => _sources.ActiveSourceCount;

    /// <summary>Any viewing session is getting this PC's sound right now.</summary>
    public bool ActiveHasSound { get { lock (_gate) return _sessions.Any(s => s.HasSound); } }

    /// <summary>Counters of the primary streaming session, or null.</summary>
    public ScreenStats? Stats { get { lock (_gate) return _sessions.FirstOrDefault(s => s.Streamed)?.Stats; } }

    public Task StartAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_options.Mode == ScreenMode.Off || _listener != null) return Task.CompletedTask;
            var listener = new TcpListener(_options.BindAddress, _options.Port);
            listener.Start();
            _listener = listener;
            _listening = new CancellationTokenSource();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync(listener, _listening.Token);
        }
        Log($"Remote screen listening on port {Port}");
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        // The reason first: cancelling the listener also cancels the session, which would then end without a Bye.
        var active = SnapshotSessions();
        EndSession("remote screen turned off");
        TcpListener? listener;
        lock (_gate)
        {
            listener = _listener;
            _listener = null;
            _listening?.Cancel();
            _listening = null;
            Port = 0;
        }
        listener?.Stop();
        if (active.Count > 0)
        {
            try { await Task.WhenAll(active.Select(s => s.Cleaned)).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch { /* best effort */ }
        }
    }

    public async Task ApplyModeAsync(ScreenMode mode)
    {
        _options.Mode = mode;
        if (mode == ScreenMode.Off) await StopAsync();
        else await StartAsync(CancellationToken.None);
    }

    /// <summary>Ends the current session (also one waiting for approval).</summary>
    public void StopSharing() => EndSession("stopped by host");

    /// <summary>Changes what is shared; running sessions restart their capture with the new scope (a viewer's own pick
    /// only survives while the host shares all monitors and lets viewers choose).</summary>
    public void SetScope(ScreenScope scope)
    {
        _options.Scope = scope;
        foreach (var s in SnapshotSessions()) s.OnHostPolicyChanged(restart: true);
    }

    /// <summary>The shared screen changed its shape (a phone was turned): every viewer gets a fresh capture in the new size.
    /// One that still holds the old capture must not hand it to the others.</summary>
    public void RestartCapture()
    {
        _sources.EndAll(ended: () =>
        {
            foreach (var s in SnapshotSessions()) s.OnHostPolicyChanged(restart: true);
        });
    }

    /// <summary>"Viewer may choose monitor" on or off; a viewer's pick is dropped when it goes off.</summary>
    public void SetViewerMayChooseMonitor(bool allowed)
    {
        _options.ViewerMayChooseMonitor = allowed;
        foreach (var s in SnapshotSessions()) s.OnHostPolicyChanged(restart: false);
    }

    /// <summary>A streaming viewer can be given control (it asked for the feature and this PC can inject input).</summary>
    public bool ActiveCanControl { get { lock (_gate) return _sessions.Any(s => s is { Streamed: true, WantsControl: true }); } }

    /// <summary>A streaming viewer controls this PC's mouse and keyboard right now.</summary>
    public bool ControlActive { get { lock (_gate) return _sessions.Any(s => s.ControlOn); } }

    /// <summary>Everyone who is viewing now, and who has control.</summary>
    public IReadOnlyList<ScreenViewer> Viewers
    {
        get { lock (_gate) return [.. _sessions.Where(s => s.Streamed).Select(s => new ScreenViewer(s.Info!, s.WantsControl, s.ControlOn))]; }
    }

    /// <summary>Gives control to one viewer, or takes it back, for its current session only.</summary>
    public bool SetControl(Guid session, bool allow)
    {
        if (SnapshotSessions().FirstOrDefault(s => s.Info?.Id == session) is not { } one) return false;
        if (allow) return one.StartControl();
        one.StopControl("stopped by host");
        return true;
    }

    // The stop hotkey and the mouse watch are one for the whole PC: on while anyone has control.
    private readonly Lock _guardGate = new();
    private int _guardUsers;
    private bool _guardHotkey;

    private bool StartGuard()
    {
        lock (_guardGate)
        {
            if (_guardUsers++ > 0) return _guardHotkey;
            try { _guardHotkey = _guard?.Start() ?? true; }
            catch (Exception) { _guardHotkey = false; }
            return _guardHotkey;
        }
    }

    private void StopGuard()
    {
        lock (_guardGate)
        {
            if (--_guardUsers > 0) return;
            try { _guard?.Stop(); } catch { /* best effort */ }
        }
    }

    /// <summary>"Allow control for this session" with one viewer; it is off again for the next session. Returns false when
    /// nobody can be given control (or the screen is paused), and also when several could: then the host must say who.
    /// Off takes control back from everyone.</summary>
    public bool SetControl(bool allow)
    {
        var sessions = SnapshotSessions();
        if (sessions.Count == 0) return false;
        if (allow)
        {
            var able = sessions.Where(s => s is { Streamed: true, WantsControl: true }).ToList();
            return able.Count == 1 && able[0].StartControl();
        }
        foreach (var s in sessions) s.StopControl("stopped by host");
        return true;
    }

    private List<Session> SnapshotSessions() { lock (_gate) return [.. _sessions]; }

    private int MaxViewers => Math.Clamp(_options.MaxConcurrentViewers, 1, ScreenProtocol.MaxConcurrentViewers);

    private void OnRevoked(AllowedDevice device)
    {
        List<Session> matches;
        lock (_gate) matches = [.. _sessions.Where(s => s.DeviceKey == device.PublicKeySpki)];
        foreach (var s in matches) s.End("device revoked");
    }

    private void EndSession(string reason)
    {
        foreach (var s in SnapshotSessions()) s.End(reason);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (ct.IsCancellationRequested) return; continue; }
            _ = Task.Run(() => HandleAsync(client, ct), CancellationToken.None);
        }
    }

    private bool Trusted(TcpClient client, out IPAddress remote)
    {
        remote = IPAddress.None;
        try
        {
            if (client.Client.LocalEndPoint is not IPEndPoint l || client.Client.RemoteEndPoint is not IPEndPoint r) return false;
            remote = NetworkClassifier.Normalize(r.Address);
            return _options.Trust.IsTrusted(l.Address, r.Address);
        }
        catch (Exception e)
        {
            if (Interlocked.Exchange(ref _trustErrorLogged, 1) == 0) Log($"Remote screen: could not check a client's network: {e.Message}");
            return false;
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken serverCt)
    {
        using var _ = client;
        if (!Trusted(client, out var ip))
        {
            Log($"Refused {ip}: untrusted network (remote screen accepts only this PC, home networks and Tailscale)");
            Reported(new ScreenEvent(ScreenEventKind.Refused, ip.ToString(), ip, "untrusted network"));
            client.Client.LingerState = new LingerOption(true, 0);
            return;
        }

        if (!EnterPending(ip))
        {
            Log($"Refused {ip}: too many connections that have not signed in");
            Reported(new ScreenEvent(ScreenEventKind.Refused, ip.ToString(), ip, "too many connections"));
            client.Client.LingerState = new LingerOption(true, 0);
            return;
        }
        var left = 0;
        void LeavePending()
        {
            if (Interlocked.Exchange(ref left, 1) == 0) ExitPending(ip);
        }

        Session? session = null;
        SslStream? ssl = null;
        try
        {
            ssl = new SslStream(client.GetStream(), false);
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(serverCt))
            {
                hs.CancelAfter(_options.HandshakeTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificateRequired = false,
                }, hs.Token);
            }

            Hello hello;
            try
            {
                hello = await ReadAsync<Hello>(ssl, MessageType.Hello, _options.HandshakeTimeout, serverCt);
            }
            catch (ScreenProtocolException e) when (e.Message.StartsWith("Unsupported protocol version", StringComparison.Ordinal))
            {
                // A viewer from another Ferry version is told why (Bye) instead of seeing the connection drop.
                Log($"Remote screen: refused a viewer speaking another protocol version ({ip})");
                Reported(new ScreenEvent(ScreenEventKind.Refused, ip.ToString(), ip, "another protocol version"));
                try { await ScreenCodec.WriteAsync(ssl, new Bye(e.Message), CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception) { /* the viewer may already be gone */ }
                return;
            }
            var name = DeviceName.Clean(hello.DeviceName);
            if (SlotTaken())
            {
                await RefuseBusyAsync(ssl, name, ip);
                return;
            }
            session = new Session(this, ssl, name, ip, hello.DevicePublicKey, serverCt, () => client.Close(), LeavePending, () => LineProbe.RoundTripMs(client.Client))
            {
                WantsPaused = _options.SendPaused && hello.Features?.Contains(ScreenProtocol.FeaturePaused) == true,
                WantsAudio = _options.SendAudio && hello.Features?.Contains(ScreenProtocol.FeatureAudio) == true,
                WantsMonitors = _options.SendMonitors && (_monitors != null || _windows != null) && hello.Features?.Contains(ScreenProtocol.FeatureMonitors) == true,
                WantsWindows = _options.SendWindows && _windows != null && hello.Features?.Contains(ScreenProtocol.FeatureWindows) == true,
                WantsControl = _options.SendControl && _inputFactory != null && hello.Features?.Contains(ScreenProtocol.FeatureControl) == true,
            };
            await session.RunAsync();
        }
        catch (Exception e) when (e is IOException or AuthenticationException or OperationCanceledException or SocketException
                                       or ObjectDisposedException)
        {
            // Handshake noise (plain bytes, port scans, closed early) or a session that ended: cleanup below.
        }
        catch (Exception e)
        {
            Log($"Remote screen: session error ({ip}): {e.GetType().Name}");
            session?.End("host error"); // the viewer is told (Bye) rather than seeing the connection drop
        }
        finally
        {
            LeavePending();
            if (session != null)
            {
                await session.CleanupAsync(); // while the TLS stream is still open, so Bye can be sent
                lock (_gate) _sessions.Remove(session);
                if (session.Streamed) ActiveChanged?.Invoke();
            }
            if (ssl != null) try { await ssl.DisposeAsync(); } catch { /* closing anyway */ }
        }
    }

    private bool SlotTaken() { lock (_gate) return _sessions.Count >= MaxViewers; }

    /// <summary>Claims one viewer slot (up to <see cref="MaxViewers"/>) after a successful login.</summary>
    private bool TryClaim(Session s)
    {
        lock (_gate)
        {
            if (_sessions.Count >= MaxViewers) return false;
            _sessions.Add(s);
            return true;
        }
    }

    private Task RefuseBusyAsync(Stream ssl, string name, IPAddress ip) =>
        RefuseBusyAsync(name, ip, bye => ScreenCodec.WriteAsync(ssl, bye, CancellationToken.None).AsTask());

    private async Task RefuseBusyAsync(string name, IPAddress ip, Func<ScreenMessage, Task> send)
    {
        Log($"Remote screen: {name} ({ip}) refused: busy ({MaxViewers} already viewing, the most at once)");
        Reported(new ScreenEvent(ScreenEventKind.Refused, name, ip, "busy"));
        await send(new Bye("busy"));
    }

    private bool EnterPending(IPAddress ip)
    {
        lock (_gate)
        {
            var mine = _pending.GetValueOrDefault(ip);
            if (mine >= _options.MaxPendingPerAddress || _pendingTotal >= _options.MaxPending) return false;
            _pending[ip] = mine + 1;
            _pendingTotal++;
            return true;
        }
    }

    private void ExitPending(IPAddress ip)
    {
        lock (_gate)
        {
            _pendingTotal--;
            if (_pending.GetValueOrDefault(ip) <= 1) _pending.Remove(ip);
            else _pending[ip]--;
        }
    }

    private static async Task<T> ReadAsync<T>(Stream s, MessageType type, TimeSpan timeout, CancellationToken ct) where T : ScreenMessage
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var m = await ScreenCodec.ReadAsync(s, cts.Token, ScreenCodec.Accept(type));
        return m as T ?? throw new ScreenProtocolException($"Expected {typeof(T).Name}, got {m.GetType().Name}.");
    }

    private void Log(string message) => Activity?.Invoke(message);

    /// <summary>
    /// One viewer, from Hello to the end. Graceful stops (Stop sharing, revoke, scope off) cancel <c>_loop</c>, which is
    /// only checked between writes so a frame is never cut in half; a stuck or silent connection is aborted by the
    /// watchdog, which closes the socket.
    /// </summary>
    private sealed class Session(ScreenServer server, SslStream ssl, string name, IPAddress ip, byte[] key,
        CancellationToken serverCt, Action abort, Action signedIn, Func<int?> lineMs)
    {
        private IReadOnlySet<MessageType>? _fromViewer;

        /// <summary>What this viewer may send while streaming: the v2 types only if it announced their feature.</summary>
        private IReadOnlySet<MessageType> FromViewer => _fromViewer ??= ScreenCodec.Accept(
        [
            MessageType.Ack, MessageType.RequestKeyframe, MessageType.Bye,
            .. WantsMonitors ? [MessageType.SelectMonitor] : Array.Empty<MessageType>(),
            .. WantsControl ? [MessageType.Pointer, MessageType.Key, MessageType.ReleaseAll] : Array.Empty<MessageType>(),
        ]);
        private readonly CancellationTokenSource _loop = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        private readonly TaskCompletionSource _cleaned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile string? _endReason;
        private volatile bool _aborted;
        private SharedSourcePool.SourceLease? _lease;

        public Task Cleaned => _cleaned.Task;
        /// <summary>Every write to the viewer goes through this (audio lane first).</summary>
        private readonly SessionWriter _writer = new(ssl, abort, server._time);
        private long _lastHeardTicks = Environment.TickCount64;

        // Flow control: at most _window.Size un-acked frames (see SendWindow; at least 2). When the window is
        // full nothing is captured until an ack makes room, so no reference frame is lost and no keyframe is needed;
        // frames are dropped (stream resumes at a keyframe) only if one is somehow produced into a full window.
        private readonly SendWindow _window = new();
        private long _lineCheckedTicks;
        private readonly SemaphoreSlim _room = new(0);
        private readonly Lock _flow = new();
        private readonly Queue<(long Pts, long Ticks)> _inFlight = new();
        private readonly AdaptiveRate _rate = new(Math.Min(server._options.MinBitrate, server._options.MaxBitrate), server._options.MaxBitrate);
        private long _sent, _acked, _dropped, _ptsBase, _lastPts;
        private long _clockStart;

        /// <summary>Ms since streaming started: the one wire timeline for video and sound. A source's own pts count
        /// from its Start, so each Start maps onto this clock at the moment it returned.</summary>
        private long SessionMs => (long)server._time.GetElapsedTime(_clockStart).TotalMilliseconds;
        private bool _needKey, _keyRequested;

        public ScreenStats Stats => new(Interlocked.Read(ref _sent), Interlocked.Read(ref _acked), Interlocked.Read(ref _dropped), _rate.Current);

        public string DeviceKey { get; } = Convert.ToBase64String(key);
        public ScreenSessionInfo? Info { get; private set; }
        public bool Streamed => Info != null;

        /// <summary>The viewer said it understands <see cref="Paused"/>.</summary>
        public bool WantsPaused { get; init; }

        /// <summary>The viewer said it plays sound (<see cref="ScreenProtocol.FeatureAudio"/>).</summary>
        public bool WantsAudio { get; init; }

        /// <summary>The viewer understands the monitor picker (and this host can list its monitors).</summary>
        public bool WantsMonitors { get; init; }

        /// <summary>The viewer understands per-window capture sources alongside monitors.</summary>
        public bool WantsWindows { get; init; }

        /// <summary>The viewer can control (and this host can inject input). Control itself stays off until allowed.</summary>
        public bool WantsControl { get; init; }

        // Monitor & window picker. The host's scope is the upper bound: a viewer's pick counts only while CanChoose.
        private readonly Lock _choice = new();
        private ScreenScope? _viewerChoice;
        private ScreenScope _shownScope = ScreenScope.AllMonitors;
        private long? _lastSelectMs;
        private volatile bool _listDirty;
        private string? _switchNote;
        public const int SelectDebounceMs = 500;
        private const int MaxCaptureRestarts = 3;
        private int _captureFailures;
        private long _captureFailedMs;

        // Input control: off until the host allows it for this session; never carried to another session.
        private readonly Lock _control = new();
        private InputRouter? _router;
        private bool _closed;
        private readonly SemaphoreSlim _inputSignal = new(0);
        private volatile bool _pictureMissing;

        public bool ControlOn { get { lock (_control) return _router?.Enabled == true; } }

        private long NowMs => (long)(server._time.GetTimestamp() * 1000.0 / server._time.TimestampFrequency);

        private bool CanChoose => server._options.ViewerMayChooseMonitor && server._options.Scope == ScreenScope.AllMonitors;

        private ScreenScope Effective => CanChoose && _viewerChoice is { } c ? c : server._options.Scope;

        // Sound: one capture at a time, started only while the picture flows and the desktop shows.
        private IAudioSource? _audio;
        private Task? _audioPump;
        private CancellationTokenSource? _audioStop;
        private volatile bool _soundBroken;
        /// <summary>The picture has been missing for <see cref="SoundPauseGrace"/> (or the screen is locked): sound waits for
        /// the next frame.</summary>
        private bool _picturePaused;
        /// <summary>When the current run of missing frames began (session clock), or null while frames flow.</summary>
        private long? _missingSince;
        private int _soundUnavailableLogged;

        public bool HasSound => _audio != null;

        /// <summary>Sound would be sent to this viewer (switch on and the viewer plays it).</summary>
        private bool SoundOffered => WantsAudio && server._options.ShareSound && server._audioFactory != null;
        public volatile ScreenScope? PendingScope;

        public void End(string reason)
        {
            _endReason ??= reason;
            _loop.Cancel();
            // Lift what the viewer holds now, not when the session task unwinds (a stuck write or app exit could come first).
            lock (_control) _closed = true;
            StopControl("session ended", notify: false);
        }

        private void SetWindow(VideoConfig config) { lock (_flow) _window.SetFps(config.Fps); }

        private bool WindowFull { get { lock (_flow) return _inFlight.Count >= _window.Size; } }

        private void Abort(string reason)
        {
            End(reason);
            _aborted = true;
            try { abort(); } catch { /* already closed */ }
        }

        public async Task RunAsync()
        {
            var ct = _loop.Token;
            var o = server._options;
            using var watchdog = new CancellationTokenSource();
            _ = WatchAsync(o, watchdog.Token);
            try { await RunCoreAsync(o, ct); }
            finally { watchdog.Cancel(); }
        }

        /// <summary>Drops a viewer that has said nothing for IdleTimeout (also during login and approval).</summary>
        private async Task WatchAsync(ScreenServerOptions o, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(250, o.IdleTimeout.TotalMilliseconds / 4)), ct);
                    if (!AwaitingHost && Environment.TickCount64 - Interlocked.Read(ref _lastHeardTicks) > (long)o.IdleTimeout.TotalMilliseconds)
                    {
                        Abort("no response from the viewer");
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>The host user is deciding: the viewer has nothing to say, so the idle rule pauses.</summary>
        private volatile bool AwaitingHost;

        private async Task RunCoreAsync(ScreenServerOptions o, CancellationToken ct)
        {
            if (server._throttle.IsBlocked(ip))
            {
                await Send(new AuthResult(false, "Too many failed attempts. Try again later."));
                return;
            }

            var paired = server._allowed.Find(key);
            var nonce = RandomNumberGenerator.GetBytes(32);
            string[] methods = paired != null ? ["key", "password", "code"] : ["password", "code"];
            await Send(new AuthChallenge(nonce, methods));
            var response = await ReadAsync<AuthResponse>(ssl, MessageType.AuthResponse, o.HandshakeTimeout, ct);
            Touch();

            // Every method must prove the device holds the key it announced (so "Always allow" stores a real key).
            var ownsKey = response.Signature != null && DeviceIdentity.Verify(key, nonce, server._fingerprint, response.Signature);
            var loggedIn = ownsKey && response.Method switch
            {
                "key" => paired != null,
                "password" => response.User != null && response.Secret != null && server._users.Authenticate(response.User, response.Secret) != null,
                "code" => server._codes.TryUse(response.Secret),
                _ => false,
            };
            if (!loggedIn)
            {
                server._throttle.RecordFailure(ip);
                server.Log($"Remote screen: {name} ({ip}) login failed");
                server.Reported(new ScreenEvent(ScreenEventKind.Refused, name, ip, "login failed"));
                await Send(new AuthResult(false, "Login failed."));
                return;
            }
            server._throttle.RecordSuccess(ip);
            signedIn();
            if (!server.TryClaim(this))
            {
                await server.RefuseBusyAsync(name, ip, Send);
                return;
            }

            var skipDialog = o.Mode == ScreenMode.OnlyAllowedDevices && response.Method == "key";
            if (!skipDialog)
            {
                await Send(new Waiting());
                server.Log($"Remote screen: {name} ({ip}) asks to view your screen — waiting for you");
                Approval answer;
                AwaitingHost = true;
                using (var ask = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    ask.CancelAfter(o.ApprovalTimeout);
                    try { answer = await server._approver.AskAsync(new ScreenApprovalRequest(name, paired?.Name, response.Method ?? "password", response.User, ip, SoundOffered), ask.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { answer = Approval.Deny; }
                    finally { AwaitingHost = false; Touch(); }
                }
                if (answer == Approval.Deny)
                {
                    server.Log($"Remote screen: {name} ({ip}) was not allowed");
                    server.Reported(new ScreenEvent(ScreenEventKind.Refused, name, ip, "the host declined"));
                    await Send(new AuthResult(false, "The host declined."));
                    return;
                }
                if (answer == Approval.AlwaysAllow) server._allowed.Add(name, key);
                server.Log($"Remote screen: {name} ({ip}) allowed{(answer == Approval.AlwaysAllow ? " (always)" : " (once)")}");
            }
            ct.ThrowIfCancellationRequested();

            // Approved: only now does anything get captured (lazily via SharedSourcePool keyed by SourceId).
            PendingScope = null;
            VideoConfig config;
            try
            {
                _lease = server._sources.Subscribe(o.Scope, _rate.Current);
                config = _lease.Config;
                _clockStart = server._time.GetTimestamp(); // SessionMs = 0 = the first source's own pts 0 …
                _ptsBase = -_lease.AgeMs; // … or its age now, when another viewer had it running already
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                server.Log($"Remote screen: {name} ({ip}) allowed, but the screen can't be captured: {e.Message}");
                End("screen unavailable");
                return;
            }
            _shownScope = o.Scope;
            SetWindow(config);
            await Send(new AuthResult(true, null));
            await Send(config);
            if (WantsMonitors)
            {
                _listDirty = false;
                await Send(BuildList());
            }
            Info = new ScreenSessionInfo(Guid.NewGuid(), name, ip, DateTime.UtcNow);
            server.Log($"Remote screen: {name} ({ip}) is viewing your screen (session {Info.Id:N})");
            server.Reported(new ScreenEvent(ScreenEventKind.ViewerJoined, name, ip));
            server.ActiveChanged?.Invoke();
            Touch();

            var reader = Task.Run(() => ReadLoopAsync(ct), CancellationToken.None);
            var inputPump = WantsControl ? Task.Run(() => InputPumpAsync(ct), CancellationToken.None) : Task.CompletedTask;
            if (o.AutoAllowControlForAllowedDevices && paired != null && response.Method == "key" && WantsControl)
                StartControl();
            long? unavailableSince = null;
            var toldPaused = false; // the viewer shows "locked" until it hears otherwise, also across a new capture
            var sentAny = false; // a fresh capture has no picture for a moment: only a pause after a frame is a real one
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (Interlocked.Exchange(ref PendingScope, null) is { } next)
                    {
                        _lease.Dispose();
                        _lease = null;
                        VideoConfig changed;
                        try
                        {
                            _lease = server._sources.Subscribe(next, _rate.Current);
                            changed = _lease.Config;
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            var fallback = o.Scope;
                            if (next == fallback)
                            {
                                server.Log($"Remote screen: can't capture the chosen screen: {e.Message}");
                                End("screen unavailable");
                                break;
                            }
                            // A viewer's pick that can't be captured (unplugged monitor / closed window): back to what the host shares.
                            server.Log($"Remote screen: {Label(next)} is not available ({e.Message}) — showing {Label(fallback)}");
                            lock (_choice) { _viewerChoice = null; _switchNote = null; }
                            try
                            {
                                _lease = server._sources.Subscribe(fallback, _rate.Current);
                                changed = _lease.Config;
                            }
                            catch (Exception again) when (again is not OperationCanceledException)
                            {
                                server.Log($"Remote screen: can't capture the chosen screen: {again.Message}");
                                End("screen unavailable");
                                break;
                            }
                            next = fallback;
                        }
                        var startedAt = SessionMs;
                        if (Interlocked.Exchange(ref _switchNote, null) is { } note) server.Log($"Remote screen: {name}: {note}");
                        lock (_control)
                        {
                            _shownScope = next;
                            _router?.SetArea(next); // lifts held input, then maps to the new monitor/window
                        }
                        // A fresh capture (and hardware encoder) has no picture for a frame or two: not a pause.
                        sentAny = false;
                        unavailableSince = null;
                        _missingSince = null;
                        SetWindow(changed);
                        server.Log($"Remote screen: {name}: the picture is now {changed.Width}×{changed.Height}");
                        await Send(changed);
                        _lease.RequestKeyframe();
                        // The new source counts from its own start (0 now, or a while ago when another viewer has it
                        // running): map that to the session clock, so time spent restarting the capture shows on the
                        // timeline, and the picture stays in step with sound.
                        lock (_flow) { _inFlight.Clear(); _ptsBase = startedAt - _lease.AgeMs; _needKey = true; }
                        if (WantsMonitors)
                        {
                            _listDirty = false; // this list is the newest state
                            await Send(BuildList());
                        }
                    }
                    if (_listDirty && WantsMonitors)
                    {
                        _listDirty = false;
                        await Send(BuildList());
                    }
                    if (WindowFull)
                    {
                        // The viewer is behind (slow link): wait for an ack instead of sending a frame to throw away.
                        await _room.WaitAsync(50, ct);
                        await UpdateSoundAsync(frameSent: false);
                        continue;
                    }
                    SourceEvent ev;
                    try { ev = await _lease.NextAsync(ct); }
                    catch (System.Threading.Channels.ChannelClosedException)
                    {
                        if (PendingScope != null) continue; // ended on purpose: a new one is asked for already
                        if (!(_lease.SourceClosed && _shownScope.Kind == CaptureSourceKind.Window))
                        {
                            // The capture or the encoder failed: start a fresh one, but not for ever.
                            if (Environment.TickCount64 - _captureFailedMs > 30_000) _captureFailures = 0;
                            _captureFailedMs = Environment.TickCount64;
                            if (++_captureFailures > MaxCaptureRestarts)
                            {
                                End("screen unavailable");
                                break;
                            }
                            server.Log($"Remote screen: the capture for {name} stopped — starting it again");
                            await Task.Delay(300 * _captureFailures, ct);
                            PendingScope ??= _shownScope;
                            continue;
                        }
                        ev = new SourceEvent(null, _lease.SourceClosed, _lease.ScreenLocked);
                    }
                    // Captured app window closed on host -> auto-fallback to All monitors (or host scope).
                    if (ev.SourceClosed && _shownScope.Kind == CaptureSourceKind.Window)
                    {
                        var fallback = o.Scope;
                        server.Log($"Remote screen: {name}: captured window closed — falling back to {Label(fallback)}");
                        lock (_choice) { _viewerChoice = null; _switchNote = null; }
                        PendingScope = fallback;
                        continue;
                    }
                    var frame = ev.Frame;
                    if (frame == null)
                    {
                        // Locked, UAC / sign-in screen, monitor gone: tell the viewer rather than freeze if it lasts.
                        var now = Environment.TickCount64;
                        unavailableSince ??= now;
                        _missingSince ??= server._time.GetTimestamp();
                        // A frame or two missing is an encoder hiccup; longer, or a lock, is a pause: the viewer is told, sound follows,
                        // and input must never reach a lock / UAC / sign-in screen: control stops, to be allowed again.
                        var locked = ev.ScreenLocked || _lease.ScreenLocked;
                        if (locked || server._time.GetElapsedTime(_missingSince.Value) >= SoundPauseGrace)
                        {
                            _picturePaused = true;
                            _pictureMissing = true;
                            StopControl(locked ? "host screen locked" : "host screen can't be shown");
                            if (sentAny && !toldPaused)
                            {
                                server.Log($"Remote screen: picture paused for {name} — the screen is locked or can't be shown");
                                toldPaused = true;
                                if (WantsPaused) await Send(new Paused(true));
                            }
                        }
                        await UpdateSoundAsync(frameSent: false);
                        if (now - unavailableSince.Value > (long)o.UnavailableTimeout.TotalMilliseconds)
                        {
                            End("screen unavailable");
                            break;
                        }
                        continue;
                    }
                    if (toldPaused)
                    {
                        toldPaused = false;
                        server.Log($"Remote screen: picture back for {name}");
                        if (WantsPaused) await Send(new Paused(false));
                    }
                    sentAny = true;
                    _pictureMissing = false;
                    unavailableSince = null;
                    _missingSince = null;
                    _picturePaused = false;
                    if (Admit(frame) is not { } wirePts) { await UpdateSoundAsync(frameSent: false); continue; }
                    await Send(new Frame(wirePts, frame.Key, frame.Data));
                    await UpdateSoundAsync(frameSent: true);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { End("connection lost"); }
            _loop.Cancel();
            try { await reader; } catch { }
            try { await inputPump; } catch { }
        }

        private static string Label(ScreenScope scope, IReadOnlyList<MonitorEntry>? list = null, IReadOnlyList<CaptureSource>? windows = null)
        {
            if (scope.WindowHandle is { } hwnd)
                return windows?.FirstOrDefault(w => w.WindowHandle == hwnd)?.Title ?? $"Window 0x{hwnd:X}";
            if (scope.MonitorIndex is not { } i) return "all monitors";
            return list?.FirstOrDefault(m => m.Index == i)?.Name ?? $"Monitor {i + 1}";
        }

        private string Label(ScreenScope scope) => Label(scope, SafeMonitors(), SafeWindows());

        private IReadOnlyList<MonitorEntry> SafeMonitors()
        {
            try { return server._monitors?.Invoke() ?? []; }
            catch (Exception) { return []; }
        }

        private IReadOnlyList<CaptureSource> SafeWindows()
        {
            try { return server._windows?.Invoke() ?? []; }
            catch (Exception) { return []; }
        }

        private static string ClampStr(string? s, int max) =>
            string.IsNullOrEmpty(s) ? "" : s.Length > max ? s[..max] : s;

        private MonitorList BuildList()
        {
            var can = CanChoose;
            MonitorEntry[] entries = can
                ? SafeMonitors().Take(ScreenProtocol.MaxMonitors)
                    .Select(m => m with { Name = ClampStr(m.Name, ScreenProtocol.MaxMonitorName) })
                    .ToArray()
                : [];
            CaptureSource[]? sources = null;
            if (can && WantsWindows)
            {
                var monSources = entries.Select(m => new CaptureSource(
                    $"monitor:{m.Index}", CaptureSourceKind.Monitor, m.Name, "", m.Width, m.Height,
                    MonitorIndex: m.Index, Primary: m.Primary, X: m.X, Y: m.Y));
                var winSources = SafeWindows()
                    .Where(w => w.Kind == CaptureSourceKind.Window && w.WindowHandle > 0 && w.Width > 0 && w.Height > 0)
                    .Take(ScreenProtocol.MaxWindows)
                    .Select(w => w with
                    {
                        Id = $"window:{w.WindowHandle}",
                        Title = ClampStr(w.Title, ScreenProtocol.MaxWindowTitle),
                        AppName = ClampStr(w.AppName, ScreenProtocol.MaxAppName),
                    });
                sources = [.. monSources, .. winSources];
            }
            int? fx = null, fy = null, fw = null, fh = null;
            if (can && _shownScope == ScreenScope.AllMonitors && entries.Length > 0 && entries.All(m => m.Width > 0 && m.Height > 0))
            {
                fx = entries.Min(m => m.X);
                fy = entries.Min(m => m.Y);
                fw = entries.Max(m => m.X + m.Width) - fx.Value;
                fh = entries.Max(m => m.Y + m.Height) - fy.Value;
            }
            return new MonitorList(entries, _shownScope.WindowHandle != null ? -1 : (_shownScope.MonitorIndex ?? -1), can)
            {
                FrameX = fx,
                FrameY = fy,
                FrameWidth = fw,
                FrameHeight = fh,
                Sources = sources,
                SelectedSourceId = WantsWindows ? _shownScope.SourceId : null,
            };
        }

        /// <summary>The host changed its scope or the "viewer may choose" setting.</summary>
        public void OnHostPolicyChanged(bool restart)
        {
            lock (_choice)
            {
                if (!CanChoose) _viewerChoice = null;
                var effective = Effective;
                if (restart || effective != _shownScope) PendingScope = effective;
                _listDirty = true;
            }
        }

        /// <summary>A viewer's pick: allowed, a monitor or window that exists, not too soon after the last — else the
        /// current list goes back so the viewer's picker shows the truth.</summary>
        private void OnSelect(SelectMonitor select)
        {
            var now = NowMs;
            lock (_choice)
            {
                // Cheap checks first: listing monitors/windows has OS cost, a viewer spamming picks must not trigger it.
                if (!CanChoose || (_lastSelectMs is { } last && now - last < SelectDebounceMs))
                {
                    _listDirty = true;
                    return;
                }
                _lastSelectMs = now; // also for a pick that turns out invalid: at most two listings a second
            }

            if (!string.IsNullOrWhiteSpace(select.SourceId) && ScreenScope.TryParseSourceId(select.SourceId, out var parsed)
                && parsed.Kind == CaptureSourceKind.Window)
            {
                if (!WantsWindows)
                {
                    _listDirty = true;
                    return;
                }
                var windows = SafeWindows();
                var target = windows.FirstOrDefault(w => w.WindowHandle == parsed.WindowHandle);
                lock (_choice)
                {
                    if (!CanChoose || target == null)
                    {
                        _listDirty = true;
                        return;
                    }
                    _viewerChoice = parsed;
                    if (parsed == _shownScope && PendingScope == null)
                    {
                        _listDirty = true;
                        return;
                    }
                    _switchNote = $"window switch → {target.Title}";
                    PendingScope = parsed;
                }
                return;
            }

            var index = select.Index;
            if (!string.IsNullOrWhiteSpace(select.SourceId) && ScreenScope.TryParseSourceId(select.SourceId, out var parsedMon)
                && parsedMon.Kind == CaptureSourceKind.Monitor)
            {
                index = parsedMon.MonitorIndex ?? -1;
            }

            var monitors = SafeMonitors();
            lock (_choice)
            {
                if (!CanChoose || (index != -1 && !monitors.Any(m => m.Index == index)))
                {
                    _listDirty = true;
                    return;
                }
                var scope = index < 0 ? ScreenScope.AllMonitors : new ScreenScope(index);
                _viewerChoice = scope;
                if (scope == _shownScope && PendingScope == null)
                {
                    _listDirty = true;
                    return;
                }
                _switchNote = $"monitor switch → {Label(scope, monitors)}";
                PendingScope = scope;
            }
        }

        /// <summary>The host allowed control for this session. False if this viewer can't be given control now.</summary>
        public bool StartControl()
        {
            if (!Streamed || !WantsControl || _pictureMissing || _loop.IsCancellationRequested) return false;
            bool hotkey;
            lock (_control)
            {
                if (_closed) return false;
                if (_router?.Enabled == true) return true;
                try { _router ??= new InputRouter(server._inputFactory!()); }
                catch (Exception e)
                {
                    server.Log($"Remote screen: control can't start: {e.Message}");
                    return false;
                }
                _router.Enable(_shownScope);
                // Under the lock with Enable: a stop can't slip in between and leave the hotkey/hook running or send
                // "on" after "off" (the writer queues in call order).
                hotkey = server.StartGuard();
                SendQuietly(new ControlState(true, null));
            }
            if (!hotkey) server.Log("Remote screen: the stop hotkey Ctrl+Alt+F12 is not available (another program uses it) — use Stop control on the banner");
            server.Log($"Remote screen: control started by {name} ({ip})");
            server.Reported(new ScreenEvent(ScreenEventKind.ControlStarted, name, ip));
            server.ActiveChanged?.Invoke();
            return true;
        }

        /// <summary>Ends control: held keys and buttons are lifted, the viewer is told (unless the session is ending).</summary>
        public void StopControl(string reason) => StopControl(reason, notify: true);

        private void StopControl(string reason, bool notify)
        {
            lock (_control)
            {
                if (_router is not { Enabled: true } router) return;
                router.Disable();
                server.StopGuard();
                if (notify) SendQuietly(new ControlState(false, reason));
            }
            server.Log($"Remote screen: control stopped ({reason})");
            if (Info != null) server.Reported(new ScreenEvent(ScreenEventKind.ControlStopped, name, ip, reason));
            server.ActiveChanged?.Invoke();
        }

        /// <summary>The host user's own mouse moved. No locks: called (via the thread pool) for every hook event.</summary>
        public void HostMouseMoved() => Volatile.Read(ref _router)?.HostMouseMoved(NowMs);

        private void OnInput(ScreenMessage m)
        {
            InputRouter? r;
            lock (_control) r = _router;
            if (r == null) return; // never allowed in this session: dropped
            switch (r.Offer(m, NowMs))
            {
                case InputOffer.Flood:
                    StopControl("too much input");
                    break;
                case InputOffer.Queued:
                    if (_inputSignal.CurrentCount == 0) _inputSignal.Release();
                    break;
            }
        }

        /// <summary>Applies queued input (moves paced by the router). Separate from the reader so a slow injection never
        /// holds up acks.</summary>
        private async Task InputPumpAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    InputRouter? r;
                    lock (_control) r = _router;
                    if (r?.Pump(NowMs) is { } wait) await _inputSignal.WaitAsync(TimeSpan.FromMilliseconds(wait), ct);
                    else await _inputSignal.WaitAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                server.Log($"Remote screen: input failed: {e.GetType().Name}");
                StopControl("host error");
            }
        }

        private void SendQuietly(ScreenMessage m) =>
            _ = Send(m).ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

        /// <summary>Decides whether a frame goes out; if so records it in flight and returns its (monotonic) wire pts.</summary>
        private long? Admit(EncodedFrame frame)
        {
            int? newRate = null;
            var requestKey = false;
            long? admit;
            lock (_flow)
            {
                if (_inFlight.Count >= _window.Size)
                {
                    _dropped++;
                    _needKey = true;
                    if (frame.Key) _keyRequested = false; // that keyframe is lost: a new one is needed
                    var before = _rate.Current;
                    if (_rate.OnSample(TimeSpan.Zero, dropped: true) != before) newRate = _rate.Current;
                    admit = null;
                }
                else if (_needKey && !frame.Key)
                {
                    // The viewer has room again: ask for a keyframe (once) and skip frames it couldn't decode.
                    _dropped++;
                    requestKey = !_keyRequested;
                    _keyRequested = true;
                    admit = null;
                }
                else
                {
                    if (frame.Key) _keyRequested = false;
                    _needKey = false;
                    _lastPts = Math.Max(_lastPts + 1, frame.PtsMs + _ptsBase);
                    _inFlight.Enqueue((_lastPts, Environment.TickCount64));
                    _sent++;
                    admit = _lastPts;
                }
            }
            if (requestKey) _lease?.RequestKeyframe();
            if (newRate is { } r) _lease?.SetBitrate(r);
            return admit;
        }

        private void OnAck(long pts)
        {
            if (pts < 0) return; // heartbeat
            int? newRate = null, line = null;
            var now = Environment.TickCount64;
            if (now - _lineCheckedTicks >= 1000) // only the read loop comes here
            {
                _lineCheckedTicks = now;
                line = lineMs();
            }
            lock (_flow)
            {
                if (line is { } l) _window.OnLine(l);
                var wasFull = _inFlight.Count >= _window.Size;
                long? sentTicks = null;
                while (_inFlight.Count > 0 && _inFlight.Peek().Pts <= pts)
                {
                    sentTicks = _inFlight.Dequeue().Ticks;
                    _acked++;
                }
                if (sentTicks is { } since) _window.OnAck((int)Math.Min(int.MaxValue, now - since), wasFull, now);
                if (sentTicks != null && _room.CurrentCount == 0) _room.Release();
                if (sentTicks is { } t)
                {
                    var before = _rate.Current;
                    if (_rate.OnSample(TimeSpan.FromMilliseconds(Environment.TickCount64 - t), dropped: false) != before) newRate = _rate.Current;
                }
            }
            if (newRate is { } r) _lease?.SetBitrate(r);
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var m = await ScreenCodec.ReadAsync(ssl, ct, FromViewer);
                    Touch();
                    switch (m)
                    {
                        case Ack a: OnAck(a.PtsMs); break;
                        case RequestKeyframe:
                            _lease?.RequestKeyframe();
                            if (WantsMonitors) _listDirty = true;
                            break;
                        case Bye: End("viewer disconnected"); return;
                        case SelectMonitor select: OnSelect(select); break;
                        case Pointer or Key or Protocol.ReleaseAll: OnInput(m); break;
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { End("connection lost"); }
            catch (Exception) { }
        }

        /// <summary>Sound may flow now: offered, not broken, the picture not paused, the session alive and the desktop
        /// showing. Checked by the video loop and by the audio pump itself, so a lock or the switch going off is obeyed
        /// at once even while the loop waits on a slow viewer or on its capture.</summary>
        private bool CanSound => SoundOffered && !_soundBroken && !_picturePaused && !_loop.IsCancellationRequested && _lease is { ScreenLocked: false };

        /// <summary>Starts sound only right after a frame went out (so never before the first picture, nor before the
        /// picture is back after a pause); stops it when the switch goes off, the desktop isn't showing (lock, UAC,
        /// sign-in), or the picture has been missing for <see cref="SoundPauseGrace"/> (a capture loss — not a single encoder
        /// hiccup), or sound broke. Checked on every loop turn.</summary>
        private async Task UpdateSoundAsync(bool frameSent)
        {
            if (!server._options.ShareSound && _soundBroken)
            {
                // Switched off after sound failed: the next switch-on tries again (and may log again).
                _soundBroken = false;
                Interlocked.Exchange(ref _soundUnavailableLogged, 0);
            }
            // The pump also ends by itself when sound must stop (lock, switch-off), even while this loop is busy: clear
            // it out here — with the "sound off" state when sound really is stopping — so a pause that is already over
            // starts a fresh pump below instead of staying silent.
            if (_audio != null && _audioPump is { IsCompleted: true }) await StopSoundAsync(sendState: !CanSound);
            if (_audio == null && !frameSent) return;
            var can = CanSound;
            if (_audio == null && can) StartSound();
            else if (_audio != null && !can) await StopSoundAsync(sendState: true);
            else if (_audio != null) _audio.FullLevel = server._options.SendFullSoundLevel;
        }

        private void StartSound()
        {
            IAudioSource source;
            try { source = server._audioFactory!(); }
            catch (Exception e)
            {
                OnSoundUnavailable(e.Message);
                return;
            }
            source.Unavailable += OnSoundUnavailable;
            source.DeviceChanged += OnSoundDeviceChanged;
            source.FullLevel = server._options.SendFullSoundLevel;
            try { source.Start(); }
            catch (Exception e) { OnSoundUnavailable(e.Message); }
            if (_soundBroken)
            {
                Release(source);
                return;
            }
            var basePts = SessionMs; // the source counts from its Start: map that onto the session timeline
            _audio = source;
            _writer.QueueAudio(new AudioState(true));
            _audioStop = CancellationTokenSource.CreateLinkedTokenSource(_loop.Token);
            var stop = _audioStop.Token;
            _audioPump = Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        var p = await source.NextAsync(stop);
                        if (stop.IsCancellationRequested) break;
                        if (!CanSound)
                        {
                            // The screen locked or the switch went off while the video loop may be blocked: stop here and
                            // drop what was queued, rather than flushing up to 500 ms of stale sound when it clears. The
                            // loop's next turn sends AudioState(false) and logs "sound off".
                            _writer.DropAudio();
                            break;
                        }
                        _writer.QueueAudio(new Audio(p.PtsMs + basePts, p.Data));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { OnSoundUnavailable(e.Message); }
            }, CancellationToken.None);
            server.Log($"Remote screen: sound on for {name}");
            server.ActiveChanged?.Invoke();
        }

        private async Task StopSoundAsync(bool sendState)
        {
            if (_audio is not { } source) return;
            _audio = null;
            _audioStop?.Cancel();
            if (_audioPump != null)
            {
                try { await _audioPump.WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* stopping anyway */ }
            }
            _audioStop?.Dispose();
            (_audioStop, _audioPump) = (null, null);
            Release(source);
            if (sendState)
            {
                _writer.QueueAudio(new AudioState(false));
                server.Log($"Remote screen: sound off for {name}");
            }
            server.ActiveChanged?.Invoke();
        }

        private void Release(IAudioSource source)
        {
            source.Unavailable -= OnSoundUnavailable;
            source.DeviceChanged -= OnSoundDeviceChanged;
            try { source.Stop(); } catch { /* best effort */ }
        }

        private void OnSoundUnavailable(string reason)
        {
            _soundBroken = true; // the picture goes on; sound stays off until the switch goes off and on again
            if (Interlocked.Exchange(ref _soundUnavailableLogged, 1) == 0) server.Log($"Remote screen: sound unavailable: {reason}");
        }

        private void OnSoundDeviceChanged(string device) => server.Log("Remote screen: sound device changed");

        private void Touch() => Interlocked.Exchange(ref _lastHeardTicks, Environment.TickCount64);

        /// <summary>Writes are not cancelled mid-message; a stuck write is ended by the watchdog closing the socket.</summary>
        private Task Send(ScreenMessage m) => _writer.SendAsync(m);

        public async Task CleanupAsync()
        {
            _loop.Cancel();
            lock (_control) _closed = true;
            StopControl("session ended", notify: false); // lifts anything still held (Ctrl, a mouse button)
            await StopSoundAsync(sendState: false);
            if (_lease != null)
            {
                try { _lease.Dispose(); } catch { /* best effort */ }
                _lease = null;
            }
            var reason = _endReason;
            if (reason != null && !_aborted && reason is not ("viewer disconnected" or "connection lost"))
            {
                try
                {
                    await _writer.SendAsync(new Bye(reason)).WaitAsync(TimeSpan.FromSeconds(2));
                    await _writer.CompleteAsync(TimeSpan.FromSeconds(1));
                    // Close our side cleanly and read off what the viewer already sent (acks): closing a socket with
                    // unread data resets it, and the viewer could lose the Bye.
                    await ssl.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(1));
                    using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    var buffer = new byte[4096];
                    while (await ssl.ReadAsync(buffer, drain.Token) > 0) { }
                }
                catch { /* best effort */ }
            }
            await _writer.DisposeAsync();
            if (Info != null)
            {
                server.Log($"Remote screen: {name} ({ip}) ended — {reason ?? "ended"}");
                server.Reported(new ScreenEvent(ScreenEventKind.ViewerLeft, name, ip, reason ?? "ended"));
            }
            _cleaned.TrySetResult();
        }
    }
}
