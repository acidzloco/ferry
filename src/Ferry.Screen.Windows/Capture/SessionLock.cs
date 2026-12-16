using System.Runtime.InteropServices;

namespace Ferry.Screen.Windows.Capture;

/// <summary>The current Windows session's lock state from WTSQuerySessionInformation (WTSSessionInfoEx).</summary>
public static partial class SessionLock
{
    private const int WtsSessionInfoEx = 25;
    private const int CurrentSession = -1;
    private const int StateLock = 0, StateUnlock = 1;

    /// <summary>True when locked, false when unlocked, null when Windows won't say.</summary>
    public static bool? IsLocked()
    {
        if (!WTSQuerySessionInformationW(0, CurrentSession, WtsSessionInfoEx, out var buffer, out var bytes) || buffer == 0)
            return null;
        try
        {
            // WTSINFOEXW { DWORD Level; union (8-aligned) { WTSINFOEX_LEVEL1_W { ULONG SessionId; int SessionState; LONG SessionFlags; ... } } }
            if (bytes < 20 || Marshal.ReadInt32(buffer, 0) != 1) return null;
            return Marshal.ReadInt32(buffer, 16) switch
            {
                StateLock => true,
                StateUnlock => false,
                _ => null,
            };
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformationW(nint server, int sessionId, int infoClass, out nint buffer, out int bytes);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint memory);
}
