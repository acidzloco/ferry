using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Screen.Viewer;

/// <summary>One viewer connection to a host (<see cref="ScreenClient"/>; fakes in tests).</summary>
public interface IScreenConnection : IAsyncDisposable
{
    /// <summary>The fingerprint the user accepted on first contact (save it as the pin); null if it was already pinned.</summary>
    string? AcceptedFingerprint { get; }

    event Action<VideoConfig>? ConfigChanged;

    /// <summary>TLS (pinned), sign-in and the host's approval. Throws ScreenCredentialsRequiredException,
    /// ScreenRefusedException, FingerprintMismatchException, AuthenticationException or IOException.</summary>
    Task<VideoConfig> ConnectAsync(ScreenCredentials credentials, IProgress<string>? status, CancellationToken ct);

    /// <summary>Frames in order; ends with ScreenEndedException when the host stops.</summary>
    IAsyncEnumerable<EncodedFrame> FramesAsync(CancellationToken ct);

    Task RequestKeyframeAsync(CancellationToken ct);
}
