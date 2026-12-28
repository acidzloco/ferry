using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ferry.Mobile.Services;

namespace Ferry.Mobile;

/// <summary>The phone app. The Android head sets <see cref="PlatformFactory"/> before Avalonia starts.</summary>
public partial class MobileApp : Application
{
    public static Func<IPlatform>? PlatformFactory { get; set; }

    /// <summary>The running app's services (null in tests, which build their own).</summary>
    public MobileComposition? Services { get; private set; }

    private static IReadOnlyList<SharedFile>? _waiting;

    /// <summary>Files from another app's Share; kept until Ferry has started. UI thread.</summary>
    public static void Receive(IReadOnlyList<SharedFile> files)
    {
        if ((Current as MobileApp)?.Services is { } app) _ = app.ShareAsync(files);
        else _waiting = files;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single && PlatformFactory?.Invoke() is { } platform)
        {
            var services = Services = new MobileComposition(platform);
            single.MainView = services.CreateMainView();
            if (_waiting is { } files)
            {
                _waiting = null;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = services.ShareAsync(files));
            }
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime life)
                life.Deactivated += (_, e) => { if (e.Kind == ActivationKind.Background) services.Shell.OnBackgrounded(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
