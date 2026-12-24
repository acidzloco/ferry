using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

/// <summary>One viewer connection to a host (<see cref="ScreenClient"/>; fakes in tests).</summary>
public interface IScreenConnection : IAsyncDisposable
{
    /// <summary>The fingerprint the user accepted on first contact (save it as the pin); null if it was already pinned.</summary>
    string? AcceptedFingerprint { get; }

    event Action<VideoConfig>? ConfigChanged;

    /// <summary>The host's screen is locked or can't be shown (true), or is back (false). Raised while reading frames.</summary>
    event Action<bool>? PausedChanged;

    /// <summary>The host starts/stops sending sound. Raised on the network reader as it arrives (not behind video decoding).</summary>
    event Action<AudioState>? AudioStateChanged;

    /// <summary>One Opus packet. Raised on the network reader as it arrives.</summary>
    event Action<Audio>? AudioReceived;

    /// <summary>TLS (pinned), sign-in and the host's approval. Throws ScreenCredentialsRequiredException,
    /// ScreenRefusedException, FingerprintMismatchException, AuthenticationException or IOException.</summary>
    Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct);

    /// <summary>Frames in order; ends with ScreenEndedException when the host stops.</summary>
    IAsyncEnumerable<EncodedFrame> FramesAsync(CancellationToken ct);

    Task RequestKeyframeAsync(CancellationToken ct);

    // ---- remote screen v2 (defaults: a connection without the features, e.g. fakes written before v2) ----

    /// <summary>The host sent a new monitor list (raised on the network reader).</summary>
    event Action<MonitorList>? MonitorsChanged { add { } remove { } }

    /// <summary>The host allowed or stopped control (raised on the network reader).</summary>
    event Action<ControlState>? ControlChanged { add { } remove { } }

    /// <summary>The last monitor list, or null when the host offers no picker (old host, or the viewer didn't ask).</summary>
    MonitorList? Monitors => null;

    /// <summary>The host allows control right now.</summary>
    bool ControlAllowed => false;

    /// <summary>Asks for a monitor (−1 = all). Ignored unless the host sent a monitor list.</summary>
    Task SelectMonitorAsync(int index, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Asks for a unified capture source ("monitor:all", "monitor:0", "window:&lt;hwnd&gt;").</summary>
    Task SelectSourceAsync(string sourceId, CancellationToken ct) =>
        ScreenScope.TryParseSourceId(sourceId, out var scope) && scope.Kind == CaptureSourceKind.Monitor
            ? SelectMonitorAsync(scope.MonitorIndex ?? -1, ct)
            : Task.CompletedTask;

    /// <summary>A <see cref="Pointer"/>, <see cref="Key"/> or <see cref="ReleaseAll"/>. Not sent unless the host has
    /// offered control (an old host would close the connection on an unknown type).</summary>
    Task SendInputAsync(ScreenMessage input, CancellationToken ct) => Task.CompletedTask;
}
