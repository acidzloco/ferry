using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Screen.Auth;
using Ferry.Screen.Viewer;

namespace Ferry.Mobile.Services;

/// <summary><see cref="User"/> (Home) turns with the phone unless its owner locked rotation; <see cref="Sensor"/> (the screen
/// viewer, the full map) always turns; the other pages are portrait.</summary>
public enum Orientation { Portrait, User, Sensor }

/// <summary>Everything Android-only, supplied by the head (fakes in tests).</summary>
public interface IPlatform
{
    /// <summary>Site passwords and keys, sealed by an Android Keystore key.</summary>
    ISecretStore Secrets { get; }
    /// <summary>This phone's screen-viewer key (Keystore, never exported).</summary>
    IDeviceSigner DeviceKey { get; }
    IStorageAccess Storage { get; }
    /// <summary>The owner grants folders one by one and may share one (Android). False: Ferry has its own folder only (iOS).</summary>
    bool HasFolderGrants => true;
    Func<IScreenDecoder> Decoder { get; }
    Func<IAudioOutput> Audio { get; }
    ITransferKeepAlive KeepAlive { get; }
    /// <summary>The app's private files folder.</summary>
    AppPaths Paths { get; }
    /// <summary>The name hosts see when this phone asks to view a screen (the phone's model).</summary>
    string DefaultDeviceName { get; }
    /// <summary>The permissions in the installed manifest (Device check shows them; no microphone, ever).</summary>
    IReadOnlyList<string> DeclaredPermissions { get; }
    void SetOrientation(Orientation o);
    /// <summary>Hides the system bars where the system allows it, and keeps the display on.</summary>
    void SetFullScreen(bool on);
    /// <summary>Leaves the screen without closing the app.</summary>
    void MoveToBack() { }
    /// <summary>Hands a file of Ferry's (the log) to the system share sheet.</summary>
    void ShareFile(string path);
    /// <summary>Finds and launches companion apps (chiaki-ng, PXPlay, PS Remote Play, Moonlight, RustDesk).</summary>
    IAppLauncher Launcher => NoAppLauncher.Instance;
    /// <summary>Android needs a Wi-Fi multicast lock to hear mDNS; desktop platforms return null.</summary>
    IDisposable? HoldMulticast() => null;

    /// <summary>The camera, for the pairing scanner only.</summary>
    IQrCamera Camera => NoCamera.Instance;

    /// <summary>True when this phone can share its screen (MediaProjection + a hardware H.264 encoder).</summary>
    bool CanShareScreen => false;

    /// <summary>Asks the system for screen-capture consent (the "Start recording or casting" prompt) and returns a factory
    /// of screen sources — one per viewer session — or null when the owner declined or the phone can't. UI thread.</summary>
    Task<Func<Ferry.Screen.Host.IScreenSource>?> RequestScreenCaptureAsync() =>
        Task.FromResult<Func<Ferry.Screen.Host.IScreenSource>?>(null);

    /// <summary>Releases a screen capture granted by <see cref="RequestScreenCaptureAsync"/> (projection + its foreground
    /// service). Safe to call when there is none.</summary>
    void EndScreenCapture() { }

    /// <summary>Calls <paramref name="onRotated"/> when the phone's display rotates (the screen source restarts so the
    /// viewer gets the new dimensions); null where the platform has no rotation.</summary>
    IDisposable? WatchDisplayRotation(Action onRotated) => null;

    /// <summary>Calls <paramref name="onStopped"/> when the system ends the screen capture itself (rotation on some
    /// phones, screen lock, the system stop button); null where the platform cannot tell.</summary>
    IDisposable? WatchScreenCaptureStopped(Action onStopped) => null;

    /// <summary>Makes a sound source for the current screen capture (phone app audio, never the microphone), or null
    /// when sound can't be captured (no capture, or the audio permission was refused). A new source per use; log gets
    /// short level/format lines for the app log (never samples).</summary>
    Func<Ferry.Screen.Host.IAudioSource>? AudioSourceFactory(Action<string>? log = null) => null;

    /// <summary>True when Ferry's AccessibilityService is enabled in Android settings (remote touch/navigation control).</summary>
    bool CanControlScreen => false;

    /// <summary>Opens Android's Accessibility settings so the owner can enable Ferry remote control.</summary>
    void RequestScreenControlSettings() { }

    /// <summary>Makes an input injector for remote control (Android AccessibilityService), or null when unavailable.</summary>
    Func<Ferry.Screen.Host.IInputInjector>? InputInjectorFactory(Action<string>? log = null) => null;

    /// <summary>The app log for this platform (the Android head mirrors it to the app's external files folder so
    /// `adb` can read it); null = the ordinary log in the private folder.</summary>
    ILog? CreateLog() => null;
}

/// <summary>A folder the user granted through the system picker. <see cref="Key"/> names it in paths ("saf:&lt;key&gt;/…").</summary>
public sealed record GrantedTree(string Key, string Uri, string Name);

/// <summary>Phone storage: granted folders (Storage Access Framework) and, when the user allows it, all files.</summary>
public interface IStorageAccess
{
    /// <summary>Opens the system folder picker; null when the user backs out. The grant is kept across restarts.</summary>
    Task<GrantedTree?> PickTreeAsync();
    IReadOnlyList<GrantedTree> PersistedTrees();
    void Forget(GrantedTree tree);
    ISafDocuments Documents { get; }
    bool AllFilesGranted { get; }
    /// <summary>Opens the system "All files access" page for Ferry.</summary>
    void RequestAllFiles();
    /// <summary>Granted folders or All-files access changed (the user came back from a system page).</summary>
    event Action? Changed;
    /// <summary>Disk folders reachable with All-files access ("/storage/emulated/0" = "Phone storage", SD cards).</summary>
    IReadOnlyList<(string Path, string Name)> DiskRoots();
}

/// <summary>Keeps transfers running while Ferry is in the background (a foreground service with a notification).</summary>
public interface ITransferKeepAlive
{
    void Start(string text);
    void Update(string text);
    void Stop();
    /// <summary>The system stopped the service itself (Android 15 time limit); any thread. Running items get paused.</summary>
    event Action? StoppedBySystem;
}
