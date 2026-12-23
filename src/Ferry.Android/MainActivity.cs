using System.Collections.Concurrent;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Ferry.Mobile;

namespace Ferry.Android;

/// <summary>The one activity. Portrait (the screen viewer switches to the sensor); rotation is handled in-process.
/// Back is handled by Ferry.Mobile's shell through Avalonia's BackRequested.</summary>
[Activity(Label = "Ferry", MainLauncher = true, Exported = true, Theme = "@style/FerryTheme", Icon = "@mipmap/ic_launcher",
    ScreenOrientation = ScreenOrientation.Portrait, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>The activity on screen (orientation, full screen, pickers and permission pages need it).</summary>
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
        OpenTab(Intent);
        if (savedInstanceState == null) Platform.IncomingShare.Open(Intent); // not again when Android rebuilds the activity
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenTab(intent);
        Platform.IncomingShare.Open(intent);
    }

    /// <summary>The transfer notification's tap opens Queue.</summary>
    private static void OpenTab(Intent? intent)
    {
        if (intent?.GetStringExtra(Platform.TransferService.TabExtra) != "queue") return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if ((Avalonia.Application.Current as MobileApp)?.Services is { } app) app.Shell.Tab = Ferry.Mobile.ViewModels.MobileTab.Queue;
        });
    }

    /// <summary>Ferry came back to the front (from the folder picker, system settings, another app).</summary>
    public static event Action? Resumed;

    private static int _nextRequest = 0x4600;
    private static readonly ConcurrentDictionary<int, TaskCompletionSource<(Result, Intent?)>> Pending = new();

    /// <summary>Starts a system page and waits for its answer; Canceled when there's no activity.</summary>
    public static Task<(Result Result, Intent? Data)> StartForResultAsync(Intent intent)
    {
        if (Current is not { } activity) return Task.FromResult((Result.Canceled, (Intent?)null));
        var code = 0x4600 + (Interlocked.Increment(ref _nextRequest) & 0xFF);
        var wait = new TaskCompletionSource<(Result, Intent?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[code] = wait;
        activity.RunOnUiThread(() =>
        {
            try
            {
#pragma warning disable CS0618, CA1422 // StartActivityForResult: fine for a single-activity app; Avalonia uses it too
                activity.StartActivityForResult(intent, code);
#pragma warning restore CS0618, CA1422
            }
            catch (ActivityNotFoundException)
            {
                if (Pending.TryRemove(code, out var w)) w.TrySetResult((Result.Canceled, null));
            }
        });
        return wait.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (Pending.TryRemove(requestCode, out var wait)) wait.TrySetResult((resultCode, data));
    }

    private static int _nextPermission = 0x4800;
    private static readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> PendingPermissions = new();

    /// <summary>Asks for one runtime permission and reports whether it is granted afterwards (false when there is no
    /// activity or the prompt is cancelled). Already-granted returns true without a prompt.</summary>
    public static Task<bool> EnsurePermissionAsync(string permission)
    {
        if (Current is not { } activity) return Task.FromResult(false);
        if (activity.CheckSelfPermission(permission) == global::Android.Content.PM.Permission.Granted) return Task.FromResult(true);
        var code = 0x4800 + (Interlocked.Increment(ref _nextPermission) & 0xFF);
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingPermissions[code] = wait;
        activity.RunOnUiThread(() =>
        {
            try
            {
                activity.RequestPermissions([permission], code);
            }
            catch (Exception)
            {
                if (PendingPermissions.TryRemove(code, out var w)) w.TrySetResult(false);
            }
        });
        return wait.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, global::Android.Content.PM.Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (PendingPermissions.TryRemove(requestCode, out var wait))
            wait.TrySetResult(grantResults.Length > 0 && grantResults[0] == global::Android.Content.PM.Permission.Granted);
    }

    protected override void OnResume()
    {
        base.OnResume();
        (Avalonia.Application.Current as MobileApp)?.Services?.Shell.OnForegrounded();
        Resumed?.Invoke();
    }

    protected override void OnStop()
    {
        // Leaving Ferry closes a remote screen (and a sign-in sheet it waits on); transfers carry on in the service.
        (Avalonia.Application.Current as MobileApp)?.Services?.Shell.OnBackgrounded();
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }
}
