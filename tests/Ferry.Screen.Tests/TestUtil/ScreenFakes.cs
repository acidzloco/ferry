using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Tests.TestUtil;

/// <summary>Produces numbered frames every 20 ms; first frame and requested ones are key.</summary>
public sealed class FakeScreenSource(FakeSourceLog log) : IScreenSource
{
    private long _pts;
    private long _started;
    private volatile bool _key = true;

    public VideoConfig Start(ScreenScope scope, int maxBitrate)
    {
        if (log.FailStart) throw new InvalidOperationException("no such monitor");
        if (log.Clock is { } clock)
        {
            if (!log.Starts.IsEmpty) clock.Advance(log.RestartDelay); // restarting capture takes time
            _started = clock.GetTimestamp();
        }
        log.Starts.Enqueue(scope);
        return new VideoConfig("h264", scope.MonitorIndex is { } i ? 1000 + i : 1920, 1080, 20, maxBitrate);
    }

    public async ValueTask<EncodedFrame?> NextAsync(CancellationToken ct)
    {
        await Task.Delay(20, ct);
        if (log.Unavailable) return null; // locked / monitor gone
        var key = _key;
        _key = false;
        _pts = log.Clock is { } clock ? (long)clock.GetElapsedTime(_started).TotalMilliseconds : _pts + 50;
        return new EncodedFrame(_pts, key, new byte[] { 0, 0, 0, 1, (byte)(key ? 0x65 : 0x41) });
    }

    public void RequestKeyframe() => _key = true;
    public bool ScreenLocked => log.Locked;
    public void SetBitrate(int bps) => log.Bitrates.Enqueue(bps);
    public void Stop() => Interlocked.Increment(ref log.Stops);
}

public sealed class FakeSourceLog
{
    public readonly ConcurrentQueue<ScreenScope> Starts = new();
    public readonly ConcurrentQueue<int> Bitrates = new();
    public int Stops;
    public volatile bool Unavailable;
    public volatile bool FailStart;
    /// <summary>The desktop isn't showing (lock/UAC). Set together with <see cref="Unavailable"/> for a real lock.</summary>
    public volatile bool Locked;
    /// <summary>When set, frames are stamped from this clock (ms since this source's Start), like the real source.</summary>
    public Microsoft.Extensions.Time.Testing.FakeTimeProvider? Clock;
    /// <summary>How far a restart (second and later Start) moves <see cref="Clock"/> on.</summary>
    public TimeSpan RestartDelay;
}

public sealed class FakeApprover : IScreenApprover
{
    public Func<string, Task<Approval>> Answer { get; set; } = _ => Task.FromResult(Approval.AllowOnce);
    public ConcurrentQueue<string> Asked { get; } = new();

    public ConcurrentQueue<bool> WithSound { get; } = new();

    public async Task<Approval> AskAsync(string deviceName, IPAddress ip, bool withSound, CancellationToken ct)
    {
        Asked.Enqueue(deviceName);
        WithSound.Enqueue(withSound);
        return await Answer(deviceName).WaitAsync(ct);
    }
}

/// <summary>A host on loopback with fakes; dispose stops it.</summary>
public sealed class ScreenHost : IAsyncDisposable
{
    public const string User = "ali", Pass = "rahsia123";
    public TempDir Dir { get; } = new();
    public FakeSourceLog Log { get; } = new();
    public FakeAudioLog AudioLog { get; } = new();
    public ScreenServerOptions Options { get; }
    public FakeApprover Approver { get; } = new();
    public AllowedDevices Allowed { get; }
    public ShareCodes Codes { get; } = new();
    public ScreenServer Server { get; }
    public ConcurrentQueue<string> Activity { get; } = new();
    public string Fingerprint { get; }

    public ScreenHost(Action<ScreenServerOptions>? configure = null, TimeProvider? time = null,
        Func<IScreenSource>? source = null, Func<IAudioSource>? audio = null)
    {
        var users = new UserStore(Dir.Combine("users.json"));
        users.AddOrUpdate(User, Pass, Dir.Path, false);
        Allowed = new AllowedDevices(Dir.Combine("screen-devices.json"));
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        Fingerprint = CertificateProvider.Fingerprint(cert);
        var options = new ScreenServerOptions
        {
            Port = 0, BindAddress = IPAddress.Loopback, Mode = ScreenMode.AskEveryTime,
            ApprovalTimeout = TimeSpan.FromSeconds(5), IdleTimeout = TimeSpan.FromSeconds(2),
        };
        configure?.Invoke(options);
        Options = options;
        Server = new ScreenServer(options, users, cert, Allowed, Codes, source ?? (() => new FakeScreenSource(Log)), Approver, time: time,
            audioFactory: audio ?? (() => AudioLog.CreateFails ? throw new System.Runtime.InteropServices.COMException("audio service down") : new FakeAudioSource(AudioLog)));
        Server.Activity += m => Activity.Enqueue(m);
    }

    public static async Task<ScreenHost> StartAsync(Action<ScreenServerOptions>? configure = null, TimeProvider? time = null,
        Func<IScreenSource>? source = null, Func<IAudioSource>? audio = null)
    {
        var h = new ScreenHost(configure, time, source, audio);
        await h.Server.StartAsync(CancellationToken.None);
        return h;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.StopAsync();
        Dir.Dispose();
    }
}

/// <summary>Protocol-level viewer for host tests (the real ScreenClient comes in Task 4).</summary>
public sealed class RawViewer : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    public SslStream Ssl { get; private set; } = null!;
    public DeviceIdentity Identity { get; }
    public string? HostFingerprint { get; private set; }

    public RawViewer(DeviceIdentity? identity = null) => Identity = identity ?? DeviceIdentity.LoadOrCreate(new InMemorySecretStore());

    public static async Task<RawViewer> ConnectAsync(int port, DeviceIdentity? identity = null)
    {
        var v = new RawViewer(identity);
        await v._tcp.ConnectAsync(IPAddress.Loopback, port);
        v.Ssl = new SslStream(v._tcp.GetStream(), false);
        await v.Ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "ferry", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, cert, _, _) => { v.HostFingerprint = CertificateProvider.Fingerprint(cert!); return true; },
        });
        return v;
    }

    public ValueTask Send(ScreenMessage m) => ScreenCodec.WriteAsync(Ssl, m, CancellationToken.None);
    public async Task<ScreenMessage> Read(int seconds = 10) =>
        await ScreenCodec.ReadAsync(Ssl, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(seconds));

    /// <summary>Hello + challenge + response. Returns the first message after the response.</summary>
    public async Task<ScreenMessage> LoginAsync(string method, string? user = null, string? secret = null, string name = "Laptop",
        string[]? features = null)
    {
        await Send(new Hello(ScreenProtocol.Version, name, Identity.PublicKey) { Features = features });
        var challenge = Assert.IsType<AuthChallenge>(await Read());
        Assert.Equal(32, challenge.Nonce.Length);
        await Send(new AuthResponse(method, user, secret, Identity.Sign(challenge.Nonce, HostFingerprint!)));
        return await Read();
    }

    /// <summary>Reads until the stream is streaming: AuthResult(true) then VideoConfig.</summary>
    public async Task<VideoConfig> ExpectStreamingAsync(ScreenMessage first)
    {
        if (first is Waiting) first = await Read();
        var ok = Assert.IsType<AuthResult>(first);
        Assert.True(ok.Ok, ok.Reason);
        return Assert.IsType<VideoConfig>(await Read());
    }

    public async Task<Frame> NextFrameAsync(bool ack = true)
    {
        while (true)
        {
            var m = await Read();
            if (m is Frame f)
            {
                if (ack) await Send(new Ack(f.PtsMs));
                return f;
            }
            if (m is Bye b) throw new IOException("bye: " + b.Reason);
        }
    }

    /// <summary>The next message that isn't a frame (frames are acked and skipped).</summary>
    public async Task<ScreenMessage> NextNonFrameAsync()
    {
        while (true)
        {
            var m = await Read();
            if (m is not Frame f) return m;
            await Send(new Ack(f.PtsMs));
        }
    }

    public void Kill() { _tcp.Client.LingerState = new LingerOption(true, 0); _tcp.Close(); }

    public async ValueTask DisposeAsync()
    {
        try { await Ssl.DisposeAsync(); } catch { }
        _tcp.Dispose();
    }
}

/// <summary>Synthetic sound: a 5-byte "packet" every 20 ms (pacing only — tests assert order and counts, not time).</summary>
public sealed class FakeAudioSource(FakeAudioLog log) : IAudioSource
{
    private long _started, _pts = -20;
    public event Action<string>? DeviceChanged;
    public event Action<string>? Unavailable;

    public void Start()
    {
        Interlocked.Increment(ref log.Starts);
        log.Current = this;
        if (log.Clock is { } clock) _started = clock.GetTimestamp();
        if (log.UnavailableReason is { } r) Unavailable?.Invoke(r);
    }

    public async ValueTask<EncodedAudio> NextAsync(CancellationToken ct)
    {
        await Task.Delay(20, ct);
        _pts = log.Clock is { } clock ? (long)clock.GetElapsedTime(_started).TotalMilliseconds : _pts + 20;
        return new EncodedAudio(_pts, new byte[] { 1, 2, 3, 4, 5 });
    }

    public void Stop() => Interlocked.Increment(ref log.Stops);
    public void RaiseDeviceChanged(string name) => DeviceChanged?.Invoke(name);
    public void RaiseUnavailable(string reason) => Unavailable?.Invoke(reason);
}

public sealed class FakeAudioLog
{
    public int Starts, Stops;
    public volatile FakeAudioSource? Current;
    public Microsoft.Extensions.Time.Testing.FakeTimeProvider? Clock;
    /// <summary>Raised from Start, e.g. "no output device".</summary>
    public volatile string? UnavailableReason;
    /// <summary>The factory throws (e.g. the Windows audio service is down).</summary>
    public volatile bool CreateFails;
}
