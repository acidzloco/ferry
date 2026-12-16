using System.Text.Json.Serialization;

namespace Ferry.Screen.Protocol;

public static class ScreenProtocol
{
    public const int Version = 1;
    public const int MaxHeaderBytes = 64 * 1024;
    public const int MaxFrameBytes = 8 * 1024 * 1024;
}

public enum MessageType : byte
{
    Hello = 1, AuthChallenge, AuthResponse, AuthResult, Waiting, VideoConfig, Frame, RequestKeyframe, Ack, Bye,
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

/// <summary>The peer broke the protocol (size, type, JSON or version). The connection must be closed.</summary>
public sealed class ScreenProtocolException(string message, Exception? inner = null) : IOException(message, inner);
