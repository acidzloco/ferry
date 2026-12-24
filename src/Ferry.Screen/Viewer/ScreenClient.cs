using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using System.Security.Authentication;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

/// <param name="Code">A 6-digit share code from the host.</param>
public sealed record ScreenCredentials(string? User, string? Password, string? Code)
{
    public static readonly ScreenCredentials None = new(null, null, null);
}

/// <summary>The host is not pairing this device and no password/code was given: ask the user, then connect again.</summary>
public sealed class ScreenCredentialsRequiredException() : Exception("Enter the host's Ferry user and password, or a share code.");

/// <summary>The host refused (login failed, declined, busy, too many attempts).</summary>
public sealed class ScreenRefusedException(string reason) : Exception(reason);

/// <summary>The stream ended from the host's side (stopped, revoked, turned off).</summary>
public sealed class ScreenEndedException(string reason) : IOException($"Screen sharing ended: {reason}.")
{
    public string Reason { get; } = reason;
}

/// <summary>
/// The viewer side. TLS pinned like FtpRemote (unknown → ask, mismatch → refuse before any login bytes); key login
/// first when the host offers it; acks every frame after the consumer has taken it, plus a heartbeat every 2 s.
/// </summary>
public sealed class ScreenClient(string host, int port, string? pinnedFingerprint, ICertificateTrust trust,
    IDeviceSigner identity, string deviceName, bool wantAudio = false, bool wantMonitors = false, bool wantControl = false,
    TimeSpan? connectTimeout = null, TimeSpan? handshakeTimeout = null, IReadOnlyList<string>? otherHosts = null,
    bool wantWindows = false)
    : IScreenConnection
{
    /// <summary>TCP + TLS + Hello until the host's first answer (challenge, AuthResult or Bye).</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);
    /// <summary>Longest silence from the host while it checks the login and waits for the owner to allow the viewer
    /// (the host's own approval dialog runs 30 s; this leaves room for it).</summary>
    public static readonly TimeSpan DefaultHandshakeTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(2);
    private readonly TimeSpan _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
    private readonly TimeSpan _handshakeTimeout = handshakeTimeout ?? DefaultHandshakeTimeout;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _life = new();
    private TcpClient? _tcp;
    private SslStream? _ssl;
    private Task? _heartbeat;
    private Task? _reader;
    /// <summary>Video-path messages (frames, config, paused, bye) in arrival order, for <see cref="FramesAsync"/>; bounded,
    /// so a host that ignores acks can't fill the viewer's memory.</summary>
    private readonly FrameInbox _inbox = new();
    internal FrameInbox Inbox => _inbox;
    private Exception? _readError;

    /// <summary>The fingerprint the user accepted on first contact (save it as the site's pin); null if it was already pinned.</summary>
    public string? AcceptedFingerprint { get; private set; }

    public VideoConfig? Config { get; private set; }

    /// <summary>Raised (on the reading thread) when the host changes resolution / shared monitor.</summary>
    public event Action<VideoConfig>? ConfigChanged;
    public event Action<bool>? PausedChanged;
    public event Action<AudioState>? AudioStateChanged;
    public event Action<Audio>? AudioReceived;
    public event Action<MonitorList>? MonitorsChanged;
    public event Action<ControlState>? ControlChanged;

    /// <summary>What this viewer announces in its Hello.</summary>
    public IReadOnlyList<string> Features { get; } =
    [
        ScreenProtocol.FeaturePaused,
        .. wantAudio ? [ScreenProtocol.FeatureAudio] : Array.Empty<string>(),
        .. wantMonitors ? [ScreenProtocol.FeatureMonitors] : Array.Empty<string>(),
        .. wantControl ? [ScreenProtocol.FeatureControl] : Array.Empty<string>(),
        .. wantWindows ? [ScreenProtocol.FeatureWindows] : Array.Empty<string>(),
    ];

    /// <summary>The last monitor list the host sent (null: no picker offered).</summary>
    public MonitorList? Monitors { get; private set; }

    /// <summary>The host allows control right now.</summary>
    public bool ControlAllowed => _control?.Allowed == true;
    private volatile ControlState? _control;

    public async Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Connecting…");
        // TCP, TLS, Hello and the host's first answer: a host that accepts the socket and then says nothing must not
        // leave the viewer on "Connecting…" for ever. The owner's certificate question and the approval wait have
        // their own rules (ct, and _handshakeTimeout below).
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(ct);
        phase.CancelAfter(_connectTimeout);
        var pt = phase.Token;
        string? seen = null;
        ScreenMessage first;
        try
        {
            if (otherHosts == null || pinnedFingerprint == null) await DialAsync(host, pt);
            else await Route.ConnectAsync([host, .. otherHosts], port, false, async (h, t) => { await DialAsync(h, t); return true; }, pt);
            if (seen == null) throw new AuthenticationException($"{host} sent no certificate.");
            if (pinnedFingerprint == null)
            {
                if (!await trust.ConfirmUnknownAsync(host, seen)) throw new AuthenticationException($"Certificate of {host} was not trusted.");
                AcceptedFingerprint = seen;
            }

            await SendAsync(new Hello(ScreenProtocol.Version, deviceName, identity.PublicKey) { Features = [.. Features] }, pt);
            first = await ScreenCodec.ReadAsync(_ssl!, pt);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDisposeSsl();
            throw new TimeoutException($"No answer from {host}:{port} within {_connectTimeout.TotalSeconds:0.#} s.");
        }

        // TCP and TLS to one address; the pin is checked before anything is sent.
        async Task DialAsync(string address, CancellationToken dt)
        {
            TryDisposeSsl();
            _tcp?.Dispose();
            _tcp = new TcpClient();
            await _tcp.ConnectAsync(address, port, dt);
            _ssl = new SslStream(_tcp.GetStream(), false);
            seen = null;
            try
            {
                await _ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = address,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    {
                        if (cert == null) return false;
                        seen = ChannelBinding.HostFingerprint(cert);
                        return pinnedFingerprint == null || string.Equals(seen, pinnedFingerprint, StringComparison.OrdinalIgnoreCase);
                    },
                }, dt);
            }
            catch (AuthenticationException) when (pinnedFingerprint != null && seen != null)
            {
                throw new FingerprintMismatchException(address, pinnedFingerprint, seen);
            }
        }

        var challenge = first switch
        {
            AuthChallenge c => c,
            Bye b => throw new ScreenRefusedException(b.Reason == "busy" ? "Someone else is already viewing this screen." : b.Reason),
            AuthResult r => throw new ScreenRefusedException(r.Reason ?? "Refused."),
            _ => throw new ScreenProtocolException($"Unexpected {first.GetType().Name}."),
        };
        if (challenge.Nonce is not { Length: 32 }) throw new ScreenProtocolException("Bad challenge.");

        var signature = identity.Sign(challenge.Nonce, seen);
        AuthResponse response;
        if (challenge.Methods.Contains("key")) response = new AuthResponse("key", null, null, signature);
        else if (!string.IsNullOrEmpty(credentials.Code)) response = new AuthResponse("code", null, credentials.Code, signature);
        else if (credentials.User != null && credentials.Password != null) response = new AuthResponse("password", credentials.User, credentials.Password, signature);
        else throw new ScreenCredentialsRequiredException();
        await SendAsync(response, ct);

        while (true)
        {
            ScreenMessage m;
            try
            {
                m = await ScreenCodec.ReadAsync(_ssl!, ct).AsTask().WaitAsync(_handshakeTimeout, ct);
            }
            catch (TimeoutException)
            {
                TryDisposeSsl(); // ends the read left waiting on the wire
                throw new TimeoutException($"The host stopped answering the handshake ({_handshakeTimeout.TotalSeconds:0.#} s) — try again.");
            }
            switch (m)
            {
                case Waiting:
                    status?.Report("Waiting for the host to allow…");
                    continue;
                case AuthResult { Ok: false } r:
                    throw new ScreenRefusedException(r.Reason ?? "Refused.");
                case AuthResult:
                    continue;
                case VideoConfig cfg:
                    Config = cfg;
                    status?.Report("Streaming");
                    _heartbeat = HeartbeatAsync(_life.Token);
                    _reader = Task.Run(() => ReadLoopAsync(_ssl!, _life.Token));
                    return cfg;
                case Bye b:
                    throw new ScreenRefusedException(b.Reason);
                default:
                    throw new ScreenProtocolException($"Unexpected {m.GetType().Name}.");
            }
        }
    }

    /// <summary>
    /// The only reader of the connection once streaming. Sound goes straight to its events (so it never waits behind
    /// video decoding); everything else goes to <see cref="FramesAsync"/> in order. A read error ends the inbox with it.
    /// </summary>
    private async Task ReadLoopAsync(SslStream ssl, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var m = await ScreenCodec.ReadAsync(ssl, ct);
                switch (m)
                {
                    case Audio a: AudioReceived?.Invoke(a); break;
                    case AudioState st: AudioStateChanged?.Invoke(st); break;
                    case MonitorList list when wantMonitors:
                        Monitors = list;
                        MonitorsChanged?.Invoke(list);
                        break;
                    case ControlState control when wantControl:
                        _control = control;
                        ControlChanged?.Invoke(control);
                        break;
                    case MonitorList or ControlState:
                        throw new ScreenProtocolException($"Unexpected {m.GetType().Name}: this viewer did not ask for it.");
                    default:
                        _inbox.Write(m);
                        if (m is Bye) { _inbox.Complete(); return; }
                        break;
                }
            }
        }
        catch (Exception e)
        {
            _readError = e;
            _inbox.Complete(e);
        }
    }

    /// <summary>Frames in order. Each is acked when the consumer asks for the next one (after it decoded this one), so
    /// the host's flow control sees the viewer's real pace. Ends with ScreenEndedException.</summary>
    public async IAsyncEnumerable<EncodedFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        if (_ssl == null || _reader == null) throw new InvalidOperationException("Not connected.");
        while (true)
        {
            object m;
            try { m = await _inbox.ReadAsync(ct); }
            catch (ChannelClosedException closed)
            {
                if (_readError != null) ExceptionDispatchInfo.Capture(_readError).Throw();
                if (closed.InnerException != null) ExceptionDispatchInfo.Capture(closed.InnerException).Throw();
                throw new IOException("The connection closed.");
            }
            switch (m)
            {
                case FrameInbox.Skipped skipped:
                    // Frames arrived faster than they were decoded and were dropped: release the host's window and
                    // restart from a keyframe.
                    await SendAsync(new Ack(skipped.ThroughPts), ct);
                    await SendAsync(new RequestKeyframe(), ct);
                    break;
                case Frame f:
                    yield return new EncodedFrame(f.PtsMs, f.Key, f.Data);
                    await SendAsync(new Ack(f.PtsMs), ct);
                    break;
                case VideoConfig cfg:
                    Config = cfg;
                    ConfigChanged?.Invoke(cfg);
                    break;
                case Paused p:
                    PausedChanged?.Invoke(p.On);
                    break;
                case Bye b:
                    throw new ScreenEndedException(b.Reason);
            }
        }
    }

    public Task RequestKeyframeAsync(CancellationToken ct) => SendAsync(new RequestKeyframe(), ct);

    public Task SelectMonitorAsync(int index, CancellationToken ct) =>
        Monitors is { CanChoose: true } ? SendAsync(new SelectMonitor(index), ct) : Task.CompletedTask;

    public Task SelectSourceAsync(string sourceId, CancellationToken ct)
    {
        if (Monitors is not { CanChoose: true }) return Task.CompletedTask;
        var idx = ScreenScope.TryParseSourceId(sourceId, out var scope) && scope.Kind == CaptureSourceKind.Monitor
            ? scope.MonitorIndex ?? -1
            : -1;
        return SendAsync(new SelectMonitor(idx) { SourceId = sourceId }, ct);
    }

    public Task SendInputAsync(ScreenMessage input, CancellationToken ct)
    {
        if (input is not (Pointer or Key or ReleaseAll)) throw new ArgumentException("Only Pointer, Key or ReleaseAll.", nameof(input));
        // Only while allowed: input sent after a stop is dropped by the host anyway, and a host that never offered
        // control (an old one) would close the connection on a type it doesn't know.
        return ControlAllowed ? SendAsync(input, ct) : Task.CompletedTask;
    }

    private async Task HeartbeatAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(Heartbeat, ct);
                await SendAsync(new Ack(-1), ct);
            }
        }
        catch (Exception) { /* connection gone; the reader reports it */ }
    }

    private void TryDisposeSsl()
    {
        try { _ssl?.Dispose(); } catch { /* already gone */ }
    }

    private async Task SendAsync(ScreenMessage m, CancellationToken ct)
    {
        var ssl = _ssl ?? throw new InvalidOperationException("Not connected.");
        await _write.WaitAsync(ct);
        try { await ScreenCodec.WriteAsync(ssl, m, CancellationToken.None); }
        finally { _write.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _life.Cancel();
        if (_ssl != null && Config != null)
        {
            try { await SendAsync(new Bye("viewer closed"), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1)); }
            catch { /* closing anyway */ }
        }
        if (_heartbeat != null) try { await _heartbeat; } catch { }
        if (_ssl != null) try { await _ssl.DisposeAsync(); } catch { }
        if (_reader != null) try { await _reader.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        _tcp?.Dispose();
    }
}
