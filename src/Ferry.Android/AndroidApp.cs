using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Ferry.Mobile;

namespace Ferry.Android;

/// <summary>The Android application: starts Avalonia with <see cref="MobileApp"/> over the phone's <see cref="AndroidPlatform"/>.</summary>
[Application]
public sealed class AndroidApp : AvaloniaAndroidApplication<MobileApp>
{
    public AndroidApp(IntPtr javaReference, JniHandleOwnership transfer) : base(javaReference, transfer) { }

    public override void OnCreate()
    {
        MobileApp.PlatformFactory = () => new AndroidPlatform(this);
        // Android's "Remove animations": the ferries then stand still between updates.
        Ferry.App.Services.ReducedMotion.Read = () => !global::Android.Animation.ValueAnimator.AreAnimatorsEnabled();
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}
