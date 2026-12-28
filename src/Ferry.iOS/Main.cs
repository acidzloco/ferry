using Avalonia;
using Avalonia.iOS;
using Ferry.Mobile;
using Foundation;
using UIKit;

namespace Ferry.iOS;

public static class Program
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

/// <summary>Starts Avalonia with <see cref="MobileApp"/> over the iPhone's <see cref="ApplePlatform"/>.</summary>
[Register("AppDelegate")]
public sealed class AppDelegate : AvaloniaAppDelegate<MobileApp>
{
    /// <summary>Portrait, except on Home, the full map and a remote screen.</summary>
    internal static UIInterfaceOrientationMask Allowed { get; set; } = UIInterfaceOrientationMask.Portrait;

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        MobileApp.PlatformFactory = () => new ApplePlatform();
        Ferry.App.Services.ReducedMotion.Read = () => UIAccessibility.IsReduceMotionEnabled;
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }

#if DEBUG
    [Export("application:didFinishLaunchingWithOptions:")]
    public new bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        var started = base.FinishedLaunching(application, launchOptions!);
        if (Environment.GetCommandLineArgs().Contains("--self-test") || NSProcessInfo.ProcessInfo.Arguments.Contains("--self-test")) _ = SelfTest.RunAsync();
        return started;
    }
#endif

    [Export("application:supportedInterfaceOrientationsForWindow:")]
    public UIInterfaceOrientationMask Orientations(UIApplication application, UIWindow? window) => Allowed;
}
