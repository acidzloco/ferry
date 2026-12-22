using Ferry.App.Services;

namespace Ferry.App.Tests;

public class AppLauncherTests
{
    private static string? FakeEnv(string name) => name switch
    {
        "LocalAppData" => @"C:\Users\u\AppData\Local",
        "ProgramFiles" => @"C:\Program Files",
        "ProgramFiles(x86)" => @"C:\Program Files (x86)",
        _ => null,
    };

    [Fact]
    public void Orbit_play_is_looked_up_in_both_install_layouts()
    {
        // Its Inno setup writes no App Paths entry, so the fixed folders are the whole lookup:
        // the setup's own "Orbit Play\Orbit Play" folder and a zip-style one below it.
        var (exe, folders) = AppLauncher.Layout(LaunchApp.OrbitPlay, FakeEnv);
        Assert.Equal("OrbitPlay.exe", exe);
        Assert.Equal([@"C:\Users\u\AppData\Local\Programs\Orbit Play\Orbit Play\OrbitPlay.exe",
                      @"C:\Users\u\AppData\Local\Programs\Orbit Play\OrbitPlay.exe"], folders);
    }

    [Fact]
    public void The_other_apps_keep_their_exe_names_and_folders()
    {
        Assert.Equal(("Moonlight.exe", @"C:\Program Files\Moonlight Game Streaming\Moonlight.exe"),
            (AppLauncher.Layout(LaunchApp.Moonlight, FakeEnv).Exe, AppLauncher.Layout(LaunchApp.Moonlight, FakeEnv).Folders[0]));
        Assert.Equal(("chiaki.exe", @"C:\Users\u\AppData\Local\Programs\chiaki-ng\chiaki.exe"),
            (AppLauncher.Layout(LaunchApp.ChiakiNg, FakeEnv).Exe, AppLauncher.Layout(LaunchApp.ChiakiNg, FakeEnv).Folders[0]));
        Assert.Equal("PXPlay.exe", AppLauncher.Layout(LaunchApp.PxPlay, FakeEnv).Exe);
        Assert.Equal("rustdesk.exe", AppLauncher.Layout(LaunchApp.RustDesk, FakeEnv).Exe);
        Assert.Equal(("RemotePlay.exe", @"C:\Program Files (x86)\Sony\PS Remote Play\RemotePlay.exe"),
            (AppLauncher.Layout(LaunchApp.PsRemotePlay, FakeEnv).Exe, AppLauncher.Layout(LaunchApp.PsRemotePlay, FakeEnv).Folders[0]));
    }
}
