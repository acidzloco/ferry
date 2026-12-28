using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Mobile.Services;
using Ferry.Screen.Auth;
using Ferry.Screen.Viewer;
using Ferry.Android.Platform;
using Orientation = Ferry.Mobile.Services.Orientation;

namespace Ferry.Android;

/// <summary>What the phone supplies to Ferry.Mobile: Keystore, storage, codec, sound, the transfer service and the activity's
/// orientation/full-screen/share.</summary>
public sealed class AndroidPlatform(Context context) : IPlatform
{
    /// <summary>The app's own id + this, as in the manifest: two builds with different ids can then be on one phone.</summary>
    private const string FileProviderSuffix = ".files";

    private readonly Lazy<ISecretStore> _secrets = new(() =>
        new SealedSecretFile(new AppPaths(context.FilesDir!.AbsolutePath).Secrets, new KeystoreSealer(),
            m => new FileLog(new AppPaths(context.FilesDir!.AbsolutePath).Logs).Info(m)));
    private readonly Lazy<IDeviceSigner> _deviceKey = new(() => new KeystoreDeviceSigner());
    private readonly Lazy<IStorageAccess> _storage = new(() => new AndroidStorageAccess(context));

    public ISecretStore Secrets => _secrets.Value;
    public IDeviceSigner DeviceKey => _deviceKey.Value;
    public IStorageAccess Storage => _storage.Value;
    private readonly Lazy<ITransferKeepAlive> _keepAlive = new(() => new AndroidKeepAlive(context));

    public Func<IScreenDecoder> Decoder => () => new MediaCodecDecoder();
    public Func<IAudioOutput> Audio => () => new AudioTrackOutput(context);
    public ITransferKeepAlive KeepAlive => _keepAlive.Value;
    public IQrCamera Camera { get; } = new Platform.QrCamera(context);
    public IAppLauncher Launcher { get; } = new AndroidAppLauncher(context);

    public AppPaths Paths { get; } = new(context.FilesDir!.AbsolutePath);

    public string DefaultDeviceName => string.IsNullOrWhiteSpace(Build.Model) ? "Android phone" : Build.Model!;

    public IReadOnlyList<string> DeclaredPermissions
    {
        get
        {
            var pm = context.PackageManager!;
            var info = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? pm.GetPackageInfo(context.PackageName!, PackageManager.PackageInfoFlags.Of((long)PackageInfoFlags.Permissions))
#pragma warning disable CA1422 // API 30–32 path
                : pm.GetPackageInfo(context.PackageName!, PackageInfoFlags.Permissions);
#pragma warning restore CA1422
            return [.. info?.RequestedPermissions ?? []];
        }
    }

    public void SetOrientation(Orientation o) => OnActivity(a =>
        a.RequestedOrientation = o switch
        {
            Orientation.Sensor => ScreenOrientation.FullSensor,
            Orientation.User => ScreenOrientation.User,
            _ => ScreenOrientation.Portrait,
        });

    /// <summary>Android drops multicast packets unless a MulticastLock is held (mDNS discovery).</summary>
    public IDisposable? HoldMulticast()
    {
        try
        {
            var wifi = context.ApplicationContext?.GetSystemService(Context.WifiService) as global::Android.Net.Wifi.WifiManager;
            var held = wifi?.CreateMulticastLock("ferry-mdns");
            if (held == null) return null;
            held.SetReferenceCounted(true);
            held.Acquire();
            return new MulticastHold(held);
        }
        catch (Exception e) when (e is Java.Lang.SecurityException or InvalidOperationException or NotSupportedException or NullReferenceException)
        {
            return null;
        }
    }

    private sealed class MulticastHold(global::Android.Net.Wifi.WifiManager.MulticastLock held) : IDisposable
    {
        public void Dispose()
        {
            try { held.Release(); } catch (Java.Lang.IllegalStateException) { }
        }
    }

    // ---- phone screen host (Phase 1: view only) ----
    private Platform.AndroidScreenCapture? _screenCapture;
    private bool _screenServiceStarted;
    private bool _audioAllowed;
    private Action? _screenStopped;

    public bool CanShareScreen => true;

    /// <summary>Android's own "Start recording or casting" prompt; then the mediaProjection foreground service, then the
    /// projection. One projection per consent; the factory makes a source per viewer session.</summary>
    public async Task<Func<Ferry.Screen.Host.IScreenSource>?> RequestScreenCaptureAsync()
    {
        EndScreenCapture();
        if (context.GetSystemService(Context.MediaProjectionService) is not global::Android.Media.Projection.MediaProjectionManager mgr) return null;
        if (mgr.CreateScreenCaptureIntent() is not { } prompt) return null;
        var (result, data) = await MainActivity.StartForResultAsync(prompt);
        if (result != Result.Ok || data == null) return null;
        // Android 14+: a foreground service of type mediaProjection must be running before getMediaProjection().
        var svc = new Intent(context, typeof(Platform.TransferService));
        svc.PutExtra(Platform.TransferService.TextExtra, "Ferry · sharing your screen");
        svc.PutExtra(Platform.TransferService.ScreenExtra, true);
        var ready = Platform.TransferService.ForegroundReadyAsync();
        try
        {
            context.StartForegroundService(svc);
            _screenServiceStarted = true;
        }
        catch (Java.Lang.IllegalStateException) { /* not allowed to start now: getMediaProjection will refuse on 14+ */ }
        // Android 14+: the mediaProjection foreground service must already be running; wait for its StartForeground.
        await Task.WhenAny(ready, Task.Delay(2000)).ConfigureAwait(true);
        global::Android.Media.Projection.MediaProjection? projection;
        try { projection = mgr.GetMediaProjection((int)result, data); }
        catch (Java.Lang.Exception) { projection = null; }
        if (projection == null)
        {
            EndScreenCapture();
            return null;
        }
        // Sound: Android's audio-record prompt is required for AudioPlaybackCapture even though nothing records from a
        // microphone (apps playing only). A refusal leaves sound off; the screen is unaffected.
        _audioAllowed = await MainActivity.EnsurePermissionAsync(global::Android.Manifest.Permission.RecordAudio);
        var capture = new Platform.AndroidScreenCapture(context.ApplicationContext!, projection, () => _screenStopped?.Invoke());
        _screenCapture = capture;
        return capture.CreateSource;
    }

    /// <summary>Sound for the current screen capture (AudioPlaybackCapture); null when the audio permission was
    /// refused or nothing is capturing.</summary>
    /// <summary>The same log in the private folder, mirrored to the app's external files folder
    /// (/sdcard/Android/data/io.github.acidzloco.ferry/files/logs) so `adb` can read the phone's log.</summary>
    public ILog CreateLog()
    {
        var inner = new FileLog(Paths.Logs);
        var ext = context.GetExternalFilesDir(null)?.AbsolutePath;
        if (string.IsNullOrEmpty(ext)) return inner;
        try { return new MirrorLog(inner, new FileLog(Path.Combine(ext, "logs"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Java.Lang.Exception) { return inner; }
    }

    private sealed class MirrorLog(ILog first, ILog second) : ILog
    {
        public void Info(string message)
        {
            first.Info(message);
            second.Info(message);
        }

        public void Error(string message, Exception? error = null)
        {
            first.Error(message, error);
            second.Error(message, error);
        }
    }

    public Func<Ferry.Screen.Host.IAudioSource>? AudioSourceFactory(Action<string>? log = null)
    {
        if (!_audioAllowed) return null;
        var capture = _screenCapture;
        return capture == null ? null : () => capture.CreateAudioSource(log);
    }

    public bool CanControlScreen => Platform.FerryControlService.Current != null;

    public void RequestScreenControlSettings() => OnActivity(a =>
    {
        var intent = new Intent(global::Android.Provider.Settings.ActionAccessibilitySettings);
        intent.AddFlags(ActivityFlags.NewTask);
        a.StartActivity(intent);
    });

    public Func<Ferry.Screen.Host.IInputInjector>? InputInjectorFactory(Action<string>? log = null) =>
        () => new Platform.AndroidInputInjector(context.ApplicationContext!, log);

    /// <summary>Calls <paramref name="onStopped"/> when the system ends the screen capture behind our back (rotation on
    /// some phones, screen lock, the system stop button).</summary>
    public IDisposable? WatchScreenCaptureStopped(Action onStopped)
    {
        _screenStopped = onStopped;
        return new ClearStopped(this);
    }

    private sealed class ClearStopped(AndroidPlatform owner) : IDisposable
    {
        void IDisposable.Dispose() => owner._screenStopped = null;
    }

    /// <summary>Rotation / size changes: the screen source restarts so the viewer gets the new dimensions.</summary>
    public IDisposable? WatchDisplayRotation(Action onRotated)
    {
        if (context.GetSystemService(Context.DisplayService) is not global::Android.Hardware.Display.DisplayManager dm) return null;
        return new ShapeWatch(dm, context, () => _screenCapture?.CapturedSize, onRotated);
    }

    /// <summary>
    /// Compares the display's size with the size being captured: when Android says the display changed, and once a second
    /// besides. Some phones (seen on a Huawei) turn without a usable message, or send it before the new size is known, and
    /// the picture then stayed small inside an upright frame.
    /// </summary>
    private sealed class ShapeWatch : Java.Lang.Object, global::Android.Hardware.Display.DisplayManager.IDisplayListener, IDisposable
    {
        private const int PollMs = 1000, SettleMs = 250;
        private readonly global::Android.Hardware.Display.DisplayManager _dm;
        private readonly Context _context;
        private readonly Func<(int Width, int Height)?> _captured;
        private readonly Action _onChanged;
        private readonly global::Android.OS.Handler _handler = new(global::Android.OS.Looper.MainLooper!);
        private (int Width, int Height)? _asked;
        private bool _closed;

        public ShapeWatch(global::Android.Hardware.Display.DisplayManager dm, Context context, Func<(int Width, int Height)?> captured, Action onChanged)
        {
            (_dm, _context, _captured, _onChanged) = (dm, context, captured, onChanged);
            dm.RegisterDisplayListener(this, _handler);
            _handler.PostDelayed(Poll, PollMs);
        }

        public void OnDisplayAdded(int displayId) { }
        public void OnDisplayRemoved(int displayId) { }
        public void OnDisplayChanged(int displayId)
        {
            if (displayId == global::Android.Views.Display.DefaultDisplay && !_closed) _handler.PostDelayed(Check, SettleMs);
        }

        private void Poll()
        {
            if (_closed) return;
            Check();
            _handler.PostDelayed(Poll, PollMs);
        }

        private void Check()
        {
            if (_closed) return;
            var now = Platform.AndroidScreenSource.DisplaySize(_context);
            if (_captured() is not { } captured || captured == now) { _asked = null; return; }
            if (_asked == now) return; // asked for already; the new capture is starting
            _asked = now;
            _onChanged();
        }

        void IDisposable.Dispose()
        {
            _closed = true;
            _handler.RemoveCallbacksAndMessages(null);
            try { _dm.UnregisterDisplayListener(this); } catch (Java.Lang.IllegalStateException) { }
        }
    }

    public void EndScreenCapture()
    {
        _audioAllowed = false;
        var capture = Interlocked.Exchange(ref _screenCapture, null);
        if (capture != null)
        {
            try { capture.Dispose(); } catch (Java.Lang.IllegalStateException) { }
        }
        if (_screenServiceStarted)
        {
            _screenServiceStarted = false;
            try { context.StopService(new Intent(context, typeof(Platform.TransferService))); }
            catch (Java.Lang.IllegalStateException) { }
        }
    }

    public void SetFullScreen(bool on) => OnActivity(a =>
    {
        if (on) a.Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else a.Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (a.Window?.InsetsController is not { } bars) return;
            if (on)
            {
                bars.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                bars.Hide(WindowInsets.Type.SystemBars());
            }
            else bars.Show(WindowInsets.Type.SystemBars());
            return;
        }
#pragma warning disable CA1422, CS0618 // API 29 fallback for Android 10
        if (a.Window?.DecorView is { } decor)
            decor.SystemUiFlags = on
                ? SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation
                    | SystemUiFlags.ImmersiveSticky | SystemUiFlags.LayoutStable
                    | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation
                : SystemUiFlags.Visible;
#pragma warning restore CA1422, CS0618
    });

    public void MoveToBack() => OnActivity(a => a.MoveTaskToBack(true));

    /// <summary>Copies the file into the cache share folder and offers it to the share sheet (read-only grant).</summary>
    public void ShareFile(string path) => OnActivity(a =>
    {
        if (!File.Exists(path)) return;
        var dir = Path.Combine(context.CacheDir!.AbsolutePath, "share");
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, Path.GetFileName(path));
        File.Copy(path, copy, overwrite: true);
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, context.PackageName + FileProviderSuffix, new Java.IO.File(copy));
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraStream, uri);
        send.PutExtra(Intent.ExtraSubject, "Ferry log");
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        a.StartActivity(Intent.CreateChooser(send, "Share Ferry log"));
    });

    private static void OnActivity(Action<MainActivity> action)
    {
        if (MainActivity.Current is { } a) a.RunOnUiThread(() => action(a));
    }

    private sealed class AndroidAppLauncher(Context context) : IAppLauncher
    {
        public string? Find(LaunchApp app)
        {
            var pm = context.PackageManager;
            if (pm == null) return null;
            string[] packages = app switch
            {
                LaunchApp.Moonlight => ["com.limelight"],
                LaunchApp.ChiakiNg => ["io.github.streetpea.chiaki_ng", "com.metallic.chiaki"],
                LaunchApp.PxPlay => ["psplay.grill.com"],
                LaunchApp.PsRemotePlay => ["com.playstation.remoteplay"],
                LaunchApp.RustDesk => ["com.carriez.flutter_h264"],
                _ => [],
            };
            foreach (var pkg in packages)
                if (pm.GetLaunchIntentForPackage(pkg) != null) return pkg;
            return null;
        }

        public void Launch(string packageName)
        {
            var intent = context.PackageManager?.GetLaunchIntentForPackage(packageName);
            if (intent == null) return;
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
    }
}
