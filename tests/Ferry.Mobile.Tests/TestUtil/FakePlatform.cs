using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Mobile.Services;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Tests.TestUtil;

public sealed class ImmediateDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

public sealed class FakeSigner(bool wrongKey = false) : IDeviceSigner
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public byte[] PublicKey => (wrongKey ? _other : _key).ExportSubjectPublicKeyInfo();
    public byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint) =>
        _key.SignData(ChannelBinding.SignedData(nonce, hostFingerprint), HashAlgorithmName.SHA256);
}

public sealed class FakeKeepAlive : ITransferKeepAlive
{
    public readonly List<string> Calls = [];
    public void Start(string text) => Calls.Add("start:" + text);
    public void Update(string text) => Calls.Add("update:" + text);
    public void Stop() => Calls.Add("stop");
    public event Action? StoppedBySystem;
    public void RaiseStoppedBySystem() => StoppedBySystem?.Invoke();
}

public sealed class FakeStorage : IStorageAccess
{
    public FakeSafDocuments Docs { get; } = new();
    public List<GrantedTree> Trees { get; } = [];
    public GrantedTree? NextPick { get; set; }
    public bool AllFilesGranted { get; set; }
    public int AllFilesRequests;
    public List<(string Path, string Name)> Disks { get; } = [];
    public ISafDocuments Documents => Docs;
    public event Action? Changed;
    public Task<GrantedTree?> PickTreeAsync()
    {
        if (NextPick is { } t) { Trees.Add(t); Changed?.Invoke(); }
        return Task.FromResult(NextPick);
    }
    public IReadOnlyList<GrantedTree> PersistedTrees() => [.. Trees];
    public void Forget(GrantedTree tree) { Trees.Remove(tree); Changed?.Invoke(); }
    public void RequestAllFiles() { AllFilesRequests++; }
    public IReadOnlyList<(string Path, string Name)> DiskRoots() => AllFilesGranted ? [.. Disks] : [];
    public void RaiseChanged() => Changed?.Invoke();
}

public sealed class FakeDecoder : IScreenDecoder
{
    public DecodedFrame? Decode(EncodedFrame frame) => new(frame.PtsMs, 2, 2, new byte[16]);
    public void Dispose() { }
}

public sealed class FakeAudio : IAudioOutput
{
    public bool Muted { get; set; }
    public int LatencyMs => 20;
    public event Action<string>? Failed { add { } remove { } }
    public Func<Memory<short>, int>? Read { get; private set; }
    public bool Disposed { get; private set; }
    public void Start(Func<Memory<short>, int> read) => Read = read;
    public void Dispose() => Disposed = true;
}

/// <summary>A camera that shows what the test holds in front of it.</summary>
public sealed class FakeCamera : IQrCamera
{
    private Action<CameraFrame>? _frame;
    private Action<string>? _failed;
    public bool Exists { get; set; } = true;
    public bool Allowed { get; set; } = true;
    public int Asked { get; private set; }
    public int Starts { get; private set; }
    public bool Running => _frame != null;
    public Task<bool> AllowAsync() { Asked++; return Task.FromResult(Allowed); }
    public IDisposable Start(Action<CameraFrame> frame, Action<string> failed)
    {
        Assert.False(Running);
        (_frame, _failed) = (frame, failed);
        Starts++;
        return new Stopper(this);
    }
    public void Fail(string why) => _failed?.Invoke(why);
    public void Show(CameraFrame frame) => _frame?.Invoke(frame);
    /// <summary>The code as a landscape sensor sees it: turned, on a grey desk.</summary>
    public static CameraFrame Frame(string text, int rotation = 90)
    {
        const int w = 1280, h = 720, square = 8;
        var code = Ferry.App.Services.QrCode.Encode(text);
        var n = code.GetLength(0);
        var grey = new byte[w * h];
        Array.Fill(grey, (byte)120);
        var (left, top) = ((w - n * square) / 2, (h - n * square) / 2);
        for (var y = -4 * square; y < (n + 4) * square; y++)
            for (var x = -4 * square; x < (n + 4) * square; x++)
            {
                if (top + y is < 0 or >= h) continue;
                var (r, c) = (Math.DivRem(y, square, out _), Math.DivRem(x, square, out _));
                var dark = y >= 0 && x >= 0 && r < n && c < n && code[n - 1 - c, r];
                grey[(top + y) * w + left + x] = dark ? (byte)25 : (byte)230;
            }
        return new CameraFrame(grey, w, h, rotation);
    }
    private sealed class Stopper(FakeCamera camera) : IDisposable
    {
        public void Dispose() => (camera._frame, camera._failed) = (null, null);
    }
}

public sealed class FakePlatform : IPlatform, IDisposable
{
    public FakeCamera FakeCamera { get; } = new();
    public IQrCamera Camera => FakeCamera;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ferry-mobile-" + Guid.NewGuid().ToString("N"));
    public FakePlatform()
    {
        Directory.CreateDirectory(_root);
        Paths = new AppPaths(_root);
        var secrets = new InMemorySecretStore();
        var signer = new FakeSigner();
        SecretsFactory = () => secrets;
        DeviceKeyFactory = () => signer;
    }
    /// <summary>What the head's lazy Keystore objects give (a broken key store throws here).</summary>
    public Func<ISecretStore> SecretsFactory { get; set; }
    public Func<IDeviceSigner> DeviceKeyFactory { get; set; }
    public ISecretStore Secrets => SecretsFactory();
    public IDeviceSigner DeviceKey => DeviceKeyFactory();
    public FakeStorage FakeStorage { get; } = new();
    public IStorageAccess Storage => FakeStorage;
    public Func<IScreenDecoder> Decoder { get; set; } = () => new FakeDecoder();
    public Func<IAudioOutput> Audio { get; set; } = () => new FakeAudio();
    public FakeKeepAlive FakeKeepAlive { get; } = new();
    public ITransferKeepAlive KeepAlive => FakeKeepAlive;
    public AppPaths Paths { get; }
    public string DefaultDeviceName => "Pixel test";
    public IReadOnlyList<string> DeclaredPermissions { get; set; } = ["android.permission.INTERNET"];
    // ---- phone screen host (Phase 1+3) ----
    public bool CanShareScreen { get; set; }
    public Func<IScreenSource>? ScreenSourceFactory { get; set; }
    public int ScreenCaptureRequests;
    public Task<Func<IScreenSource>?> RequestScreenCaptureAsync()
    {
        ScreenCaptureRequests++;
        return Task.FromResult(CanShareScreen ? ScreenSourceFactory : null);
    }
    public bool CanControlScreen { get; set; }
    public Func<IInputInjector>? InputFactory { get; set; }
    public int ControlSettingsRequests;
    public void RequestScreenControlSettings() => ControlSettingsRequests++;
    public Func<IInputInjector>? InputInjectorFactory(Action<string>? log = null) => CanControlScreen ? InputFactory : null;
    public List<string> Calls { get; } = [];
    public void MoveToBack() => Calls.Add("back");
    public void SetOrientation(Orientation o) => Calls.Add("orientation:" + o);
    public void SetFullScreen(bool on) => Calls.Add("fullscreen:" + on);
    public List<string> Shared { get; } = [];
    public void ShareFile(string path) => Shared.Add(path);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }
}

/// <summary>A remote-screen connection that never touches the network.</summary>
public sealed class FakeConnection : IScreenConnection
{
    public event Action<AudioState>? AudioStateChanged;
    public event Action<Audio>? AudioReceived { add { } remove { } }
    public event Action<VideoConfig>? ConfigChanged { add { } remove { } }
    public event Action<bool>? PausedChanged;
    public Func<ScreenCredentials, IProgress<string>?, Task<VideoConfig>> OnConnect { get; set; } =
        (_, _) => Task.FromResult(new VideoConfig("h264", 1280, 720, 30, 4_000_000));
    public Channel<EncodedFrame> Frames { get; } = Channel.CreateUnbounded<EncodedFrame>();
    public Exception? EndWith { get; set; }
    public string? AcceptedFingerprint { get; set; }
    public bool Disposed;
    public void Pause(bool on) => PausedChanged?.Invoke(on);
    public void RaiseAudioState(AudioState state) => AudioStateChanged?.Invoke(state);
    public void End(Exception e) { EndWith = e; Frames.Writer.TryComplete(); }
    public Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct) => OnConnect(credentials, status);
    public async IAsyncEnumerable<EncodedFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (await Frames.Reader.WaitToReadAsync(ct))
            while (Frames.Reader.TryRead(out var f)) yield return f;
        if (EndWith != null) throw EndWith;
    }
    public Task RequestKeyframeAsync(CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() { Disposed = true; Frames.Writer.TryComplete(); return ValueTask.CompletedTask; }

    public event Action<MonitorList>? MonitorsChanged;
    public MonitorList? Monitors { get; private set; }
    public List<int> Selected { get; } = [];
    public void RaiseMonitors(MonitorList list) { Monitors = list; MonitorsChanged?.Invoke(list); }
    public Task SelectMonitorAsync(int index, CancellationToken ct) { lock (Selected) Selected.Add(index); return Task.CompletedTask; }
}
