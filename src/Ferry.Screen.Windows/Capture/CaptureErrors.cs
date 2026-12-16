namespace Ferry.Screen.Windows.Capture;

/// <summary>The screen can't be captured right now (locked, UAC prompt, display change, session switch).</summary>
public sealed class CaptureLostException(string reason) : Exception(reason);

public static class CaptureErrors
{
    /// <summary>
    /// HRESULTs after which duplication must be recreated: ACCESS_LOST (mode change, full-screen app, Win+L),
    /// SESSION_DISCONNECTED, DEVICE_REMOVED/RESET, ACCESS_DENIED (secure desktop: UAC, lock screen), UNSUPPORTED.
    /// </summary>
    public static bool IsLost(int hr) => (uint)hr switch
    {
        0x887A0026 or 0x887A0028 or 0x887A0005 or 0x887A0007 or 0x80070005 or 0x887A002B or 0x887A0004 => true,
        _ => false,
    };

    public static string Describe(int hr) => IsLost(hr) ? "screen locked or changing" : $"capture error 0x{hr:X8}";
}
