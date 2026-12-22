using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;
using Android.Runtime;

namespace Ferry.Android.Platform;

/// <summary>
/// The dataSync foreground service that keeps transfers running in the background: a "Transfers" notification (tap opens
/// Queue), a high-performance Wi-Fi lock and a partial wake lock, both released when it stops. Declared in
/// AndroidManifest.xml under this Java name.
/// </summary>
[Register("io/github/acidzloco/ferry/TransferService")]
public sealed class TransferService : Service
{
    public const string ChannelId = "transfers";
    public const string TextExtra = "ferry.text";
    public const string TabExtra = "ferry.tab";
    /// <summary>Set when the service is also keeping screen sharing alive (foregroundServiceType mediaProjection).</summary>
    public const string ScreenExtra = "ferry.screen";
    private static volatile bool _wantScreen;

    /// <summary>True while the screen host runs: the service keeps the mediaProjection type on every start (a plain
    /// dataSync start while sharing must never drop it - Android would stop the projection), and the transfer keep-alive
    /// does not stop the service.</summary>
    public static bool ScreenActive => _wantScreen;
    private const int NotificationId = 4601;
    private WifiManager.WifiLock? _wifi;
    private PowerManager.WakeLock? _wake;

    /// <summary>The system ended the service itself (Android 15 dataSync time limit).</summary>
    public static event Action? StoppedBySystem;

    private static volatile TaskCompletionSource<bool>? _foregroundReady;

    /// <summary>Completes when the next OnStartCommand reaches StartForeground (Android 14+ needs the mediaProjection
    /// foreground service running before getMediaProjection is allowed).</summary>
    public static Task ForegroundReadyAsync()
    {
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _foregroundReady = wait;
        return wait.Task;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var notification = Build(this, intent?.GetStringExtra(TextExtra) ?? "Ferry · transfers");
        if (intent?.GetBooleanExtra(ScreenExtra, false) == true) _wantScreen = true;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                var types = ForegroundService.TypeDataSync;
                if (_wantScreen) types |= ForegroundService.TypeMediaProjection;
                StartForeground(NotificationId, notification, types);
            }
            else StartForeground(NotificationId, notification);
            _foregroundReady?.TrySetResult(true);
        }
        catch (Java.Lang.IllegalStateException)
        {
            // ForegroundServiceStartNotAllowedException (Android 15: the day's dataSync time is used up, or Ferry was in
            // the background): same as a timeout — pause the transfers, don't crash.
            StoppedBySystem?.Invoke();
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        if (_wifi == null && GetSystemService(WifiService) is WifiManager wifi)
        {
#pragma warning disable CA1422 // FULL_HIGH_PERF: deprecated on 34+ but still honoured; LOW_LATENCY would need the screen on
            _wifi = wifi.CreateWifiLock(global::Android.Net.WifiMode.FullHighPerf, "Ferry:transfers");
#pragma warning restore CA1422
            _wifi?.SetReferenceCounted(false);
            _wifi?.Acquire();
        }
        if (_wake == null && GetSystemService(PowerService) is PowerManager power)
        {
            _wake = power.NewWakeLock(WakeLockFlags.Partial, "Ferry:transfers");
            _wake?.SetReferenceCounted(false);
            _wake?.Acquire();
        }
        return StartCommandResult.NotSticky;
    }

    public override void OnTimeout(int startId, ForegroundService fgsType)
    {
        StoppedBySystem?.Invoke();
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    public override void OnDestroy()
    {
        _wantScreen = false;
        if (_wifi is { IsHeld: true } w) w.Release();
        if (_wake is { IsHeld: true } k) k.Release();
        _wifi = null;
        _wake = null;
        base.OnDestroy();
    }

    /// <summary>Changes the notification text while the service runs.</summary>
    public static void Update(Context context, string text)
    {
        if (context.GetSystemService(NotificationService) is NotificationManager nm) nm.Notify(NotificationId, Build(context, text));
    }

    private static Notification Build(Context context, string text)
    {
        if (context.GetSystemService(NotificationService) is NotificationManager nm && nm.GetNotificationChannel(ChannelId) == null)
            nm.CreateNotificationChannel(new NotificationChannel(ChannelId, "Transfers", NotificationImportance.Low)
            {
                Description = "Shown while Ferry is moving files.",
            });
        var open = new Intent(context, typeof(MainActivity));
        open.PutExtra(TabExtra, "queue");
        open.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        var tap = PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        return new Notification.Builder(context, ChannelId)
            .SetContentTitle("Ferry")!
            .SetContentText(text)!
            .SetSmallIcon(Resource.Mipmap.ic_launcher)!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!
            .SetContentIntent(tap)!
            .Build()!;
    }
}
