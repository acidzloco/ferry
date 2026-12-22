using System.Globalization;
using Ferry.Mobile.Services;

namespace Ferry.Mobile.ViewModels;

/// <summary>
/// Keeps the transfer service (notification) in step with the queue: on while anything runs, text updated at most once a
/// second, off 10 s after the queue went idle (work that comes back sooner keeps it on).
/// </summary>
public sealed class TransferKeepAlive(ITransferKeepAlive platform, TimeProvider time)
{
    public static readonly TimeSpan UpdateEvery = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan StopAfter = TimeSpan.FromSeconds(10);
    private bool _on;
    private long _lastUpdate;
    private long? _idleSince;

    /// <summary>The system stopped the service (Android 15's dataSync time limit): it's off; new work starts it again.</summary>
    public void OnStoppedBySystem()
    {
        _on = false;
        _idleSince = null;
    }

    /// <param name="sharing">Text for the foreground notification while the phone shares files (no transfers running): keeps
    /// the service on so the FTP server is not frozen in the background.</param>
    public void Update(int running, long done, long total, string? sharing = null)
    {
        var now = time.GetTimestamp();
        string? text = null;
        if (running > 0)
        {
            var pct = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : 0;
            text = string.Create(CultureInfo.InvariantCulture, $"Ferry · {running} {(running == 1 ? "transfer" : "transfers")} · {pct} %");
        }
        else if (sharing != null) text = sharing;
        if (text != null)
        {
            _idleSince = null;
            if (!_on)
            {
                platform.Start(text);
                _on = true;
                _lastUpdate = now;
            }
            else if (time.GetElapsedTime(_lastUpdate, now) >= UpdateEvery)
            {
                platform.Update(text);
                _lastUpdate = now;
            }
            return;
        }
        if (!_on) return;
        _idleSince ??= now;
        if (time.GetElapsedTime(_idleSince.Value, now) < StopAfter) return;
        platform.Stop();
        _on = false;
        _idleSince = null;
    }
}
