namespace Ferry.App.Services;

public enum CloseKind { UserClose, AppExit, SessionEnd }

public enum CloseAction { Hide, Exit, Stay }

/// <summary>Tray-mode decisions: whether X hides or exits, the one-time notice, the tray tooltip and launch flag.</summary>
public sealed class LifecycleController(Func<AppSettings> settings, Action<AppSettings> save, Func<bool> keepAlive, Func<bool>? dialogOpen = null)
{
    public const string TrayFlag = "--tray";

    public const string TrayNotice =
        "Ferry is still running in the tray (next to the clock) so the server and transfers keep going.\n\n" +
        "On Windows 11 the icon may be under the hidden icons arrow (^). " +
        "Click the icon to open Ferry, or right-click it and choose Exit to quit.";

    /// <summary>X hides only when the user wants tray mode and there is something to keep alive; sign-out and Exit always exit.</summary>
    public CloseAction OnClose(CloseKind kind, out string? notice)
    {
        notice = null;
        // A question is on screen (e.g. a file conflict): hiding would bury it and stall the transfers.
        if (kind == CloseKind.UserClose && dialogOpen?.Invoke() == true) return CloseAction.Stay;
        var s = settings();
        if (kind != CloseKind.UserClose || !s.CloseToTray || !keepAlive()) return CloseAction.Exit;
        if (!s.TrayNoticeShown)
        {
            s.TrayNoticeShown = true;
            save(s);
            notice = TrayNotice;
        }
        return CloseAction.Hide;
    }

    public static bool IsTrayLaunch(IEnumerable<string> args) =>
        args.Any(a => string.Equals(a, TrayFlag, StringComparison.OrdinalIgnoreCase));

    public static string TrayTooltip(bool serverRunning, int port) =>
        serverRunning ? $"Ferry — server on (port {port})" : "Ferry — server off";

    /// <summary>Text for "exit anyway?" when transfers would be dropped; null when nothing is active.</summary>
    public static string? ExitWarning(int activeTransfers) => activeTransfers <= 0 ? null :
        $"{activeTransfers} {(activeTransfers == 1 ? "transfer is" : "transfers are")} still queued, running or waiting for you. " +
        "Exit anyway? Unfinished files are kept and can be resumed next time.";
}
