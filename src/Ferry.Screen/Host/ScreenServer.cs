using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    private readonly Func<IScreenSource> _sourceFactory;
    private readonly IScreenApprover _approver;
    private readonly LoginThrottle _throttle;
    /// <summary>The session clock that stamps the wire timeline (video and sound). Injected in tests.</summary>
    /// <summary>How long the picture must be missing before sound pauses with it: longer than an encoder hiccup (a busy
    /// GPU can skip a frame or two), shorter than a real capture loss.</summary>
    public static readonly TimeSpan SoundPauseGrace = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _time;
    private readonly Func<IAudioSource>? _audioFactory;
    private readonly Lock _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _listening;
    private Session? _session; // holds the single slot from a successful login until the session ends
    private readonly Dictionary<IPAddress, int> _pending = [];
    private int _pendingTotal;
    private int _trustErrorLogged;

    public ScreenServer(ScreenServerOptions options, UserStore users, X509Certificate2 certificate, AllowedDevices allowed,
        ShareCodes codes, Func<IScreenSource> sourceFactory, IScreenApprover approver, LoginThrottle? throttle = null,
        TimeProvider? time = null, Func<IAudioSource>? audioFactory = null)
    {
        _audioFactory = audioFactory;
        _time = time ?? TimeProvider.System;
        _options = options;
        _users = users;
        _certificate = certificate;
        _fingerprint = ChannelBinding.HostFingerprint(certificate);
        _allowed = allowed;
        _codes = codes;
        _sourceFactory = sourceFactory;
        _approver = approver;
        _throttle = throttle ?? new LoginThrottle();
        _allowed.Revoked += OnRevoked;
    }

    public event Action? ActiveChanged;
    public event Action<string>? Activity;

    public ScreenMode Mode => _options.Mode;
    public bool IsListening => _listener != null;
    /// <summary>The bound port (0 when not listening).</summary>
    public int Port { get; private set; }

    /// <summary>The streaming session, if any (sessions still logging in or awaiting approval are not "active").</summary>
    public ScreenSessionInfo? Active { get { lock (_gate) return _session?.Info; } }

    /// <summary>The viewing session is getting this PC's sound right now.</summary>
    public bool ActiveHasSound { get { lock (_gate) return _session?.HasSound == true; } }

    /// <summary>Counters of the streaming session, or null.</summary>
    public ScreenStats? Stats { get { lock (_gate) return _session is { Streamed: true } s ? s.Stats : null; } }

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

    public Task StopAsync()
    {
        // The reason first: cancelling the listener also cancels the session, which would then end without a Bye.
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
        return Task.CompletedTask;
    }

    public async Task ApplyModeAsync(ScreenMode mode)
    {
        _options.Mode = mode;
        if (mode == ScreenMode.Off) await StopAsync();
        else await StartAsync(CancellationToken.None);
    }

    /// <summary>Ends the current session (also one waiting for approval).</summary>
    public void StopSharing() => EndSession("stopped by host");

    /// <summary>Changes what is shared; a running session restarts its capture with the new scope.</summary>
    public void SetScope(ScreenScope scope)
    {
        _options.Scope = scope;
        lock (_gate) if (_session != null) _session.PendingScope = scope;
    }

    private void OnRevoked(AllowedDevice device)
    {
        lock (_gate)
            if (_session?.DeviceKey != device.PublicKeySpki) return;
        EndSession("device revoked");
    }

    private void EndSession(string reason)
    {
        Session? s;
        lock (_gate) s = _session;
        s?.End(reason);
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
            client.Client.LingerState = new LingerOption(true, 0);
            return;
        }

        if (!EnterPending(ip))
        {
            Log($"Refused {ip}: too many connections that have not signed in");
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

            var hello = await ReadAsync<Hello>(ssl, MessageType.Hello, _options.HandshakeTimeout, serverCt);
            var name = DeviceName.Clean(hello.DeviceName);
            if (SlotTaken())
            {
                await RefuseBusyAsync(ssl, name, ip);
                return;
            }
            session = new Session(this, ssl, name, ip, hello.DevicePublicKey, serverCt, () => client.Close(), LeavePending)
            {
                WantsPaused = _options.SendPaused && hello.Features?.Contains(ScreenProtocol.FeaturePaused) == true,
                WantsAudio = _options.SendAudio && hello.Features?.Contains(ScreenProtocol.FeatureAudio) == true,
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
                lock (_gate) if (_session == session) _session = null;
                if (session.Streamed) ActiveChanged?.Invoke();
            }
            if (ssl != null) try { await ssl.DisposeAsync(); } catch { /* closing anyway */ }
        }
    }

    private bool SlotTaken() { lock (_gate) return _session != null; }

    /// <summary>Claims the single viewer slot (after a successful login).</summary>
    private bool TryClaim(Session s)
    {
        lock (_gate)
        {
            if (_session != null) return false;
            _session = s;
            return true;
        }
    }

    private Task RefuseBusyAsync(Stream ssl, string name, IPAddress ip) =>
        RefuseBusyAsync(name, ip, bye => ScreenCodec.WriteAsync(ssl, bye, CancellationToken.None).AsTask());

    private async Task RefuseBusyAsync(string name, IPAddress ip, Func<ScreenMessage, Task> send)
    {
        Log($"Remote screen: {name} ({ip}) refused: busy (someone is already viewing)");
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
        CancellationToken serverCt, Action abort, Action signedIn)
    {
        private static readonly IReadOnlySet<MessageType> FromViewer =
            ScreenCodec.Accept(MessageType.Ack, MessageType.RequestKeyframe, MessageType.Bye);
        private readonly CancellationTokenSource _loop = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        private volatile string? _endReason;
        private volatile bool _aborted;
        private IScreenSource? _source;
        /// <summary>Every write to the viewer goes through this (audio lane first).</summary>
        private readonly SessionWriter _writer = new(ssl, abort, server._time);
        private long _lastHeardTicks = Environment.TickCount64;

        // Flow control: at most _maxInFlight un-acked frames (about 250 ms of video, at least 2). When the window is
        // full nothing is captured until an ack makes room, so no reference frame is lost and no keyframe is needed;
        // frames are dropped (stream resumes at a keyframe) only if one is somehow produced into a full window.
        private int _maxInFlight = 2;
        private readonly SemaphoreSlim _room = new(0);
        private readonly Lock _flow = new();
        private readonly Queue<(long Pts, long Ticks)> _inFlight = new();
        private readonly AdaptiveRate _rate = new(1_000_000, server._options.MaxBitrate);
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
        }

        private void SetWindow(VideoConfig config) => _maxInFlight = Math.Max(2, (int)Math.Ceiling(config.Fps / 4.0));

        private bool WindowFull { get { lock (_flow) return _inFlight.Count >= _maxInFlight; } }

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
                    try { answer = await server._approver.AskAsync(name, ip, SoundOffered, ask.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { answer = Approval.Deny; }
                    finally { AwaitingHost = false; Touch(); }
                }
                if (answer == Approval.Deny)
                {
                    server.Log($"Remote screen: {name} ({ip}) was not allowed");
                    await Send(new AuthResult(false, "The host declined."));
                    return;
                }
                if (answer == Approval.AlwaysAllow) server._allowed.Add(name, key);
                server.Log($"Remote screen: {name} ({ip}) allowed{(answer == Approval.AlwaysAllow ? " (always)" : " (once)")}");
            }
            ct.ThrowIfCancellationRequested();

            // Approved: only now does anything get captured.
            PendingScope = null;
            VideoConfig config;
            try
            {
                _source = server._sourceFactory();
                config = _source.Start(o.Scope, _rate.Current);
                _clockStart = server._time.GetTimestamp(); // SessionMs = 0 = the first source's own pts 0
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                server.Log($"Remote screen: {name} ({ip}) allowed, but the screen can't be captured: {e.Message}");
                End("screen unavailable");
                return;
            }
            SetWindow(config);
            await Send(new AuthResult(true, null));
            await Send(config);
            Info = new ScreenSessionInfo(Guid.NewGuid(), name, ip, DateTime.UtcNow);
            server.Log($"Remote screen: {name} ({ip}) is viewing your screen (session {Info.Id:N})");
            server.ActiveChanged?.Invoke();
            Touch();

            var reader = Task.Run(() => ReadLoopAsync(ct), CancellationToken.None);
            long? unavailableSince = null;
            var sentAny = false; // a fresh capture has no picture for a moment: only a pause after a frame is a real one
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (PendingScope is { } next)
                    {
                        PendingScope = null;
                        _source.Stop();
                        _source = server._sourceFactory();
                        VideoConfig changed;
                        try { changed = _source.Start(next, _rate.Current); }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            server.Log($"Remote screen: can't capture the chosen screen: {e.Message}");
                            End("screen unavailable");
                            break;
                        }
                        var startedAt = SessionMs;
                        SetWindow(changed);
                        await Send(changed);
                        _source.RequestKeyframe();
                        // The new source counts from 0 again: map it to now on the session clock, so time spent
                        // restarting the capture shows on the timeline (and stays in step with sound).
                        lock (_flow) { _inFlight.Clear(); _ptsBase = startedAt; _needKey = true; }
                    }
                    if (WindowFull)
                    {
                        // The viewer is behind (slow link): wait for an ack instead of capturing a frame to throw away.
                        await _room.WaitAsync(50, ct);
                        await UpdateSoundAsync(frameSent: false);
                        continue;
                    }
                    var frame = await _source.NextAsync(ct);
                    if (frame == null)
                    {
                        // Locked, UAC / sign-in screen, monitor gone: tell the viewer rather than freeze if it lasts.
                        var now = Environment.TickCount64;
                        if (unavailableSince == null && sentAny)
                        {
                            server.Log($"Remote screen: picture paused for {name} — the screen is locked or can't be shown");
                            if (WantsPaused) await Send(new Paused(true));
                        }
                        unavailableSince ??= now;
                        _missingSince ??= server._time.GetTimestamp();
                        // A frame or two missing is an encoder hiccup; longer, or a lock, is a pause: sound follows it.
                        if (_source.ScreenLocked || server._time.GetElapsedTime(_missingSince.Value) >= SoundPauseGrace)
                            _picturePaused = true;
                        await UpdateSoundAsync(frameSent: false);
                        if (now - unavailableSince.Value > (long)o.UnavailableTimeout.TotalMilliseconds)
                        {
                            End("screen unavailable");
                            break;
                        }
                        continue;
                    }
                    if (unavailableSince != null && sentAny)
                    {
                        server.Log($"Remote screen: picture back for {name}");
                        if (WantsPaused) await Send(new Paused(false));
                    }
                    sentAny = true;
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
        }

        /// <summary>Decides whether a frame goes out; if so records it in flight and returns its (monotonic) wire pts.</summary>
        private long? Admit(EncodedFrame frame)
        {
            int? newRate = null;
            var requestKey = false;
            long? admit;
            lock (_flow)
            {
                if (_inFlight.Count >= _maxInFlight)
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
            if (requestKey) _source?.RequestKeyframe();
            if (newRate is { } r) _source?.SetBitrate(r);
            return admit;
        }

        private void OnAck(long pts)
        {
            if (pts < 0) return; // heartbeat
            int? newRate = null;
            lock (_flow)
            {
                long? sentTicks = null;
                while (_inFlight.Count > 0 && _inFlight.Peek().Pts <= pts)
                {
                    sentTicks = _inFlight.Dequeue().Ticks;
                    _acked++;
                }
                if (sentTicks != null && _room.CurrentCount == 0) _room.Release();
                if (sentTicks is { } t)
                {
                    var before = _rate.Current;
                    if (_rate.OnSample(TimeSpan.FromMilliseconds(Environment.TickCount64 - t), dropped: false) != before) newRate = _rate.Current;
                }
            }
            if (newRate is { } r) _source?.SetBitrate(r);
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
                        case RequestKeyframe: _source?.RequestKeyframe(); break;
                        case Bye: End("viewer disconnected"); return;
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { End("connection lost"); }
            catch (Exception) { }
        }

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
            if (_audio == null && !frameSent) return;
            var can = SoundOffered && !_soundBroken && !_picturePaused && !_loop.IsCancellationRequested && _source is { ScreenLocked: false };
            if (_audio == null && can) StartSound();
            else if (_audio != null && !can) await StopSoundAsync(sendState: true);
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
            await StopSoundAsync(sendState: false);
            if (_source != null)
            {
                try { _source.Stop(); } catch { /* best effort */ }
                _source = null;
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
            if (Info != null) server.Log($"Remote screen: {name} ({ip}) ended — {reason ?? "ended"}");
        }
    }
}
