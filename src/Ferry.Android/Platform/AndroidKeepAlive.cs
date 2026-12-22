using Android;
using Android.Content;
using Android.Content.PM;
using Ferry.Mobile.Services;

namespace Ferry.Android.Platform;

/// <summary>Starts, updates and stops the transfer service; the first start asks for notifications (Android 13+).</summary>
public sealed class AndroidKeepAlive : ITransferKeepAlive
{
    private readonly Context _context;
    private bool _asked;

    public AndroidKeepAlive(Context context)
    {
        _context = context;
        TransferService.StoppedBySystem += () => StoppedBySystem?.Invoke();
    }

    public event Action? StoppedBySystem;

    public void Start(string text)
    {
        AskForNotifications();
        var intent = new Intent(_context, typeof(TransferService));
        intent.PutExtra(TransferService.TextExtra, text);
        try
        {
            _context.StartForegroundService(intent);
        }
        catch (Java.Lang.IllegalStateException)
        {
            // ForegroundServiceStartNotAllowedException: Ferry is in the background; the queue keeps going while it can.
        }
    }

    public void Update(string text) => TransferService.Update(_context, text);

    public void Stop()
    {
        if (TransferService.ScreenActive) return; // the screen host still needs the mediaProjection foreground service
        _context.StopService(new Intent(_context, typeof(TransferService)));
    }

    private void AskForNotifications()
    {
        if (_asked) return;
        _asked = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) AskForNotifications33();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private void AskForNotifications33()
    {
        if (_context.CheckSelfPermission(Manifest.Permission.PostNotifications) == Permission.Granted) return;
        if (MainActivity.Current is { } activity)
            activity.RunOnUiThread(() => activity.RequestPermissions([Manifest.Permission.PostNotifications], 0x4700));
    }
}
