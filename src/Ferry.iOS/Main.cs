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
    /// <summary>Portrait, except while a remote screen is open.</summary>
    internal static UIInterfaceOrientationMask Allowed { get; set; } = UIInterfaceOrientationMask.Portrait;

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        MobileApp.PlatformFactory = () => new ApplePlatform();
        Ferry.App.Services.ReducedMotion.Read = () => UIAccessibility.IsReduceMotionEnabled;
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }

    [Export("application:supportedInterfaceOrientationsForWindow:")]
    public UIInterfaceOrientationMask Orientations(UIApplication application, UIWindow? window) => Allowed;
}
