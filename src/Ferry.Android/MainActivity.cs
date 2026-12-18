using Android.App;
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
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>The activity on screen (orientation, full screen, pickers and permission pages need it).</summary>
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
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
