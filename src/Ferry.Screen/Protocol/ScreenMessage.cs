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

    /// <summary>In <see cref="Hello.Features"/>: the viewer understands <see cref="MonitorList"/> and may send
    /// <see cref="SelectMonitor"/>. The host never announces it: its first MonitorList tells the viewer.</summary>
    public const string FeatureMonitors = "monitors";

    /// <summary>In <see cref="Hello.Features"/>: the viewer understands <see cref="ControlState"/> and may send
    /// <see cref="Pointer"/>, <see cref="Key"/> and <see cref="ReleaseAll"/> — only while the host allows control.</summary>
    public const string FeatureControl = "control";

    /// <summary>In <see cref="Hello.Features"/>: the viewer understands <see cref="MonitorList.Sources"/> (app windows
    /// alongside monitors) and may send <see cref="SelectMonitor.SourceId"/>.</summary>
    public const string FeatureWindows = "windows";

    /// <summary>Most monitors a <see cref="MonitorList"/> carries, and the longest name in it.</summary>
    public const int MaxMonitors = 16, MaxMonitorName = 64;

    /// <summary>Most app windows a <see cref="MonitorList.Sources"/> carries, longest title/app name, and concurrent viewer cap.</summary>
    public const int MaxWindows = 64, MaxWindowTitle = 128, MaxAppName = 64, MaxConcurrentViewers = 8;

    /// <summary>Pointer coordinates are normalised to 0..MaxCoordinate over the picture being shown.</summary>
    public const int MaxCoordinate = 65535;
}

public enum MessageType : byte
{
    Hello = 1, AuthChallenge, AuthResponse, AuthResult, Waiting, VideoConfig, Frame, RequestKeyframe, Ack, Bye, Paused, AudioState, Audio,
    // Remote screen v2 (feature-flagged; numbers above never change).
    MonitorList, SelectMonitor, ControlState, Pointer, Key, ReleaseAll,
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

public enum CaptureSourceKind { Monitor, Window }

/// <summary>Unified capturable source: either a physical monitor or a user-facing desktop app window.</summary>
public sealed record CaptureSource(
    string Id,
    CaptureSourceKind Kind,
    string Title,
    string AppName,
    int Width,
    int Height,
    int MonitorIndex = -1,
    long WindowHandle = 0,
    bool Primary = false,
    int X = 0,
    int Y = 0);

/// <param name="Index">The host's capture index (the same as <c>ScreenScope.MonitorIndex</c>).</param>
public sealed record MonitorEntry(int Index, string Name, int Width, int Height, bool Primary, int X = 0, int Y = 0);

/// <summary>Host → viewer (only to viewers with <see cref="ScreenProtocol.FeatureMonitors"/>): the monitors the viewer
/// may pick from, which one is shown (−1 = all) and whether picking is allowed right now.</summary>
public sealed record MonitorList(MonitorEntry[] Monitors, int Selected, bool CanChoose) : ScreenMessage
{
    public override MessageType Type => MessageType.MonitorList;

    /// <summary>Combined virtual-desktop rectangle when streaming all monitors (null from older hosts).</summary>
    public int? FrameX { get; init; }
    public int? FrameY { get; init; }
    public int? FrameWidth { get; init; }
    public int? FrameHeight { get; init; }

    /// <summary>Unified capture sources (physical monitors first, followed by open app windows). Null for older viewers.</summary>
    public CaptureSource[]? Sources { get; init; }

    /// <summary>Active source identifier (e.g. "monitor:all", "monitor:0", "window:12345"). Null for older viewers.</summary>
    public string? SelectedSourceId { get; init; }
}

/// <summary>Viewer → host: show this monitor (−1 = all) or unified <see cref="SourceId"/>. The host answers with a <see cref="MonitorList"/>.</summary>
public sealed record SelectMonitor(int Index) : ScreenMessage
{
    public override MessageType Type => MessageType.SelectMonitor;

    /// <summary>Optional unified source id ("monitor:all", "monitor:0", "window:&lt;hwnd&gt;"). Null = legacy monitor index.</summary>
    public string? SourceId { get; init; }
}

/// <summary>Host → viewer (only to viewers with <see cref="ScreenProtocol.FeatureControl"/>): control is allowed for
/// this session, or stopped (with the reason).</summary>
public sealed record ControlState(bool Allowed, string? Reason) : ScreenMessage
{
    public override MessageType Type => MessageType.ControlState;
}

public enum PointerAction { Move, Down, Up, Wheel, HWheel }

public enum MouseButton { Left, Right, Middle, X1, X2 }

/// <summary>Viewer → host while control is allowed.</summary>
/// <param name="X">0..<see cref="ScreenProtocol.MaxCoordinate"/> across the picture being shown.</param>
/// <param name="Delta">Wheel movement (120 = one notch); 0 for other actions.</param>
public sealed record Pointer(PointerAction Action, int X, int Y, MouseButton Button, int Delta) : ScreenMessage
{
    public override MessageType Type => MessageType.Pointer;
}

/// <summary>Viewer → host while control is allowed: a Windows virtual-key goes down or up.</summary>
/// <param name="Scan">0 = the host derives it from <paramref name="Vk"/> with its own keyboard layout.</param>
/// <param name="Extended">Arrows, Home/End, PgUp/PgDn, Insert/Delete, right Ctrl/Alt, numpad Enter/divide…</param>
public sealed record Key(int Vk, int Scan, bool Down, bool Extended) : ScreenMessage
{
    public override MessageType Type => MessageType.Key;
}

/// <summary>Viewer → host: lift every key and button held for this viewer (focus lost, pointer left).</summary>
public sealed record ReleaseAll : ScreenMessage
{
    public override MessageType Type => MessageType.ReleaseAll;
}

/// <summary>The peer broke the protocol (size, type, JSON or version). The connection must be closed.</summary>
public sealed class ScreenProtocolException(string message, Exception? inner = null) : IOException(message, inner);
