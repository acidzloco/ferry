using System.Diagnostics;

namespace Ferry.Screen.Windows.Capture;

/// <summary>
/// Whether the user's own desktop is what the monitors show. Any one of these means it is not, and nothing may be shared:
/// the input desktop isn't "Default" (UAC, switching); the session is locked (on Windows 11 the input desktop still
/// reads "Default" for almost the whole lock); LogonUI.exe runs in this session (lock, sign-in, Ctrl+Alt+Del). The
/// process scan is the costly one, so its answer is reused for <c>processEvery</c>.
/// </summary>
public sealed class SecureScreenCheck
{
    private readonly Func<bool> _inputDesktopIsDefault;
    private readonly Func<bool?> _sessionLocked;
    private readonly Func<bool> _logonUiRunning;
    private readonly TimeProvider _time;
    private readonly TimeSpan _processEvery;
    private DateTimeOffset _scannedAt = DateTimeOffset.MinValue;
    private bool _logonUi;

    public SecureScreenCheck()
        : this(InputDesktop.IsUserDesktop, SessionLock.IsLocked, LogonUiRunning, TimeProvider.System, TimeSpan.FromMilliseconds(500)) { }

    internal SecureScreenCheck(Func<bool> inputDesktopIsDefault, Func<bool?> sessionLocked, Func<bool> logonUiRunning,
        TimeProvider time, TimeSpan processEvery)
    {
        _inputDesktopIsDefault = inputDesktopIsDefault;
        _sessionLocked = sessionLocked;
        _logonUiRunning = logonUiRunning;
        _time = time;
        _processEvery = processEvery;
    }

    public bool UserDesktopShowing()
    {
        if (!_inputDesktopIsDefault()) return false;
        if (_sessionLocked() == true) return false;
        var now = _time.GetUtcNow();
        if (now - _scannedAt >= _processEvery)
        {
            _logonUi = _logonUiRunning();
            _scannedAt = now;
        }
        return !_logonUi;
    }

    public static bool LogonUiRunning()
    {
        var session = Process.GetCurrentProcess().SessionId;
        var found = false;
        foreach (var p in Process.GetProcessesByName("LogonUI"))
        {
            try { found |= p.SessionId == session; }
            catch (InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        return found;
    }
}
