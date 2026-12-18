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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single && PlatformFactory?.Invoke() is { } platform)
        {
            var services = Services = new MobileComposition(platform);
            single.MainView = services.CreateMainView();
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime life)
                life.Deactivated += (_, e) => { if (e.Kind == ActivationKind.Background) services.Shell.OnBackgrounded(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
