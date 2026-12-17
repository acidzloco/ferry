using System.Text.Json.Serialization;

namespace Ferry.Screen.Protocol;

public static class ScreenProtocol
{
    public const int Version = 1;
    public const int MaxHeaderBytes = 64 * 1024;
    public const int MaxFrameBytes = 8 * 1024 * 1024;

    /// <summary>In <see cref="Hello.Features"/>: the viewer understands <see cref="Paused"/>. Features, not a version bump:
    /// a 0.5 host refuses any Hello whose version isn't 1, and a 0.5 viewer fails on a message type it doesn't know.</summary>
    public const string FeaturePaused = "paused";

    /// <summary>In <see cref="Hello.Features"/>: the viewer plays <see cref="Audio"/>. Only such viewers ever get sound.</summary>
    public const string FeatureAudio = "audio";

    /// <summary>Largest <see cref="Audio"/> payload (an Opus frame is at most 1275 bytes).</summary>
    public const int MaxAudioBytes = 4096;
}

public enum MessageType : byte
{
    Hello = 1, AuthChallenge, AuthResponse, AuthResult, Waiting, VideoConfig, Frame, RequestKeyframe, Ack, Bye, Paused, AudioState, Audio,
}

/// <summary>One message on the screen channel. Only <see cref="Frame"/> carries a binary payload.</summary>
public abstract record ScreenMessage
{
    [JsonIgnore] public abstract MessageType Type { get; }
}

/// <param name="DevicePublicKey">The viewer's ECDSA P-256 public key (SPKI).</param>
public sealed record Hello(int Version, string DeviceName, byte[] DevicePublicKey) : ScreenMessage
{
    public override MessageType Type => MessageType.Hello;

    /// <summary>Optional extras the viewer understands (null from Ferry 0.5).</summary>
    public string[]? Features { get; init; }
}

/// <param name="Nonce">32 fresh random bytes per challenge.</param>
/// <param name="Methods">What the host accepts now: "key", "password", "code".</param>
public sealed record AuthChallenge(byte[] Nonce, string[] Methods) : ScreenMessage
{
    public override MessageType Type => MessageType.AuthChallenge;
}

/// <param name="Method">"key", "password" or "code".</param>
/// <param name="Secret">Password or share code (inside TLS only; never logged).</param>
/// <param name="Signature">For "key": signature over nonce ‖ host certificate fingerprint.</param>
public sealed record AuthResponse(string Method, string? User, string? Secret, byte[]? Signature) : ScreenMessage
{
    public override MessageType Type => MessageType.AuthResponse;
}

public sealed record AuthResult(bool Ok, string? Reason) : ScreenMessage
{
    public override MessageType Type => MessageType.AuthResult;
}

/// <summary>The host user is being asked to allow the session.</summary>
public sealed record Waiting : ScreenMessage
{
    public override MessageType Type => MessageType.Waiting;
}

public sealed record VideoConfig(string Codec, int Width, int Height, int Fps, int MaxBitrate) : ScreenMessage
{
    public override MessageType Type => MessageType.VideoConfig;
}

public sealed record Frame(long PtsMs, bool Key, [property: JsonIgnore] ReadOnlyMemory<byte> Data) : ScreenMessage
{
    public override MessageType Type => MessageType.Frame;
}

public sealed record RequestKeyframe : ScreenMessage
{
    public override MessageType Type => MessageType.RequestKeyframe;
}

public sealed record Ack(long PtsMs) : ScreenMessage
{
    public override MessageType Type => MessageType.Ack;
}

public sealed record Bye(string Reason) : ScreenMessage
{
    public override MessageType Type => MessageType.Bye;
}

/// <summary>The host's screen can't be shown (locked, sign-in, UAC) or is back. Only to viewers with the feature.</summary>
public sealed record Paused(bool On) : ScreenMessage
{
    public override MessageType Type => MessageType.Paused;
}

/// <summary>Host → viewer: sound starts (On) or stops. Only sent to viewers with <see cref="ScreenProtocol.FeatureAudio"/>,
/// after the first <see cref="VideoConfig"/>.</summary>
public sealed record AudioState(bool On, string Codec = "opus", int SampleRate = 48000, int Channels = 2, int FrameMs = 20) : ScreenMessage
{
    public override MessageType Type => MessageType.AudioState;
}

/// <param name="PtsMs">On the same wire timeline as <see cref="Frame.PtsMs"/>.</param>
/// <param name="Data">One Opus packet (binary payload).</param>
public sealed record Audio(long PtsMs, [property: JsonIgnore] ReadOnlyMemory<byte> Data) : ScreenMessage
{
    public override MessageType Type => MessageType.Audio;
}

/// <summary>The peer broke the protocol (size, type, JSON or version). The connection must be closed.</summary>
public sealed class ScreenProtocolException(string message, Exception? inner = null) : IOException(message, inner);
