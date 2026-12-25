using Ferry.App.Services;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.iOS.Platform;
using Ferry.Mobile.Services;
using Ferry.Screen.Auth;
using Ferry.Screen.Viewer;
using Foundation;
using UIKit;

namespace Ferry.iOS;

/// <summary>What the iPhone supplies to Ferry.Mobile. It views and controls others; it shares neither its screen nor its
/// files (iOS stops an app's servers in the background and lets no app control the phone).</summary>
public sealed class ApplePlatform : IPlatform
{
    private readonly Lazy<ISecretStore> _secrets;
    private readonly Lazy<IDeviceSigner> _deviceKey;

    public ApplePlatform()
    {
        Paths = new AppPaths(Path.Combine(Folder(NSSearchPathDirectory.ApplicationSupportDirectory), "Ferry"));
        Directory.CreateDirectory(Paths.Root);
        _secrets = new(() => new SealedSecretFile(Paths.Secrets, new KeychainSealer(), m => new FileLog(Paths.Logs).Info(m)));
        _deviceKey = new(() => DeviceIdentity.LoadOrCreate(Secrets));
        Storage = new AppleStorage(Folder(NSSearchPathDirectory.DocumentDirectory));
    }

    private static string Folder(NSSearchPathDirectory which) =>
        NSSearchPath.GetDirectories(which, NSSearchPathDomain.User)[0];

    public ISecretStore Secrets => _secrets.Value;
    public IDeviceSigner DeviceKey => _deviceKey.Value;
    public IStorageAccess Storage { get; }
    public Func<IScreenDecoder> Decoder => () => new VideoToolboxDecoder();
    public Func<IAudioOutput> Audio => () => new AudioQueueOutput();
    public ITransferKeepAlive KeepAlive { get; } = new AppleKeepAlive();
    public IQrCamera Camera { get; } = new AppleCamera();
    public AppPaths Paths { get; }
    public string DefaultDeviceName => string.IsNullOrWhiteSpace(UIDevice.CurrentDevice.Name) ? "iPhone" : UIDevice.CurrentDevice.Name;
    public IReadOnlyList<string> DeclaredPermissions => [];
    public bool HasFolderGrants => false;

    public void SetOrientation(Orientation o) => OnUi(() =>
    {
        AppDelegate.Allowed = o == Orientation.Portrait ? UIInterfaceOrientationMask.Portrait : UIInterfaceOrientationMask.AllButUpsideDown;
        Top()?.SetNeedsUpdateOfSupportedInterfaceOrientations();
    });

    public void SetFullScreen(bool on) => OnUi(() => UIApplication.SharedApplication.IdleTimerDisabled = on);

    public void ShareFile(string path) => OnUi(() =>
    {
        if (!File.Exists(path) || Top() is not { View: { } view } top) return;
        var sheet = new UIActivityViewController([NSUrl.FromFilename(path)], null);
        if (sheet.PopoverPresentationController is { } pop) pop.SourceView = view; // an iPad needs an anchor
        top.PresentViewController(sheet, true, null);
    });

    private static UIViewController? Top() => UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
        .SelectMany(s => s.Windows).FirstOrDefault(w => w.IsKeyWindow)?.RootViewController;

    private static void OnUi(Action action) => UIApplication.SharedApplication.InvokeOnMainThread(action);
}

/// <summary>One place for files: Ferry's own folder, which the Files app shows under On My iPhone.</summary>
internal sealed class AppleStorage(string documents) : IStorageAccess
{
    public Task<GrantedTree?> PickTreeAsync() => Task.FromResult<GrantedTree?>(null);
    public IReadOnlyList<GrantedTree> PersistedTrees() => [];
    public void Forget(GrantedTree tree) { }
    public ISafDocuments Documents => throw new NotSupportedException("iOS has no granted folders.");
    public bool AllFilesGranted => true;
    public void RequestAllFiles() { }
    public event Action? Changed { add { } remove { } }
    public IReadOnlyList<(string Path, string Name)> DiskRoots() => [(documents, "On this iPhone")];
}

/// <summary>iOS gives an app in the background a short while to finish; then the running files are paused.</summary>
internal sealed class AppleKeepAlive : ITransferKeepAlive
{
    private nint _task = UIApplication.BackgroundTaskInvalid;

    public event Action? StoppedBySystem;

    public void Start(string text) => UIApplication.SharedApplication.InvokeOnMainThread(() =>
    {
        if (_task != UIApplication.BackgroundTaskInvalid) return;
        _task = UIApplication.SharedApplication.BeginBackgroundTask(() => { StoppedBySystem?.Invoke(); End(); });
    });

    public void Update(string text) { }

    public void Stop() => UIApplication.SharedApplication.InvokeOnMainThread(End);

    private void End()
    {
        if (_task == UIApplication.BackgroundTaskInvalid) return;
        UIApplication.SharedApplication.EndBackgroundTask(_task);
        _task = UIApplication.BackgroundTaskInvalid;
    }
}
