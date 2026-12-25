using System.Net;

namespace Ferry.Screen.Host;

/// <summary>What a viewer did, for the Logbook.</summary>
public enum ScreenEventKind { ViewerJoined, ViewerLeft, ControlStarted, ControlStopped, Refused }

/// <summary>
/// A viewer joined or left the screen, got or lost control (<paramref name="Reason"/> says why it stopped), or was
/// refused. <paramref name="Device"/> is the name the viewer sent (self-reported, untrusted: escape it before
/// showing) or the address when no name is known yet. Reporting only — nothing here changes the session.
/// </summary>
public sealed record ScreenEvent(ScreenEventKind Kind, string Device, IPAddress Ip, string? Reason = null);
