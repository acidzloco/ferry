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
}
