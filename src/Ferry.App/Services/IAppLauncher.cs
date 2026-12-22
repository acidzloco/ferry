using System.Diagnostics;
using Microsoft.Win32;

namespace Ferry.App.Services;

/// <summary>Apps Ferry can start for "Play". Ferry never bundles or downloads them.</summary>
public enum LaunchApp { Moonlight, ChiakiNg, PsRemotePlay, RustDesk, PxPlay, OrbitPlay }

/// <summary>Finds and starts an installed app (fakes in tests).</summary>
public interface IAppLauncher
{
    /// <summary>The app's executable when installed, else null.</summary>
    string? Find(LaunchApp app);

    void Launch(string path);
}

/// <summary>No apps (platforms without launching, and the default in tests).</summary>
public sealed class NoAppLauncher : IAppLauncher
{
    public static NoAppLauncher Instance { get; } = new();
    public string? Find(LaunchApp app) => null;
    public void Launch(string path) { }
}

/// <summary>Windows: the "App Paths" registration first, then the installers' usual folders.</summary>
public sealed class AppLauncher : IAppLauncher
{
    public string? Find(LaunchApp app)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var (exe, folders) = Layout(app, Environment.GetEnvironmentVariable);
        return AppPath(exe) ?? folders.FirstOrDefault(File.Exists);
    }

    /// <summary>The executable name and the installer's usual folders for an app (no registry, no disk behind this
    /// table: paths never come from settings, a site or anything a user or network can set).</summary>
    public static (string Exe, IReadOnlyList<string> Folders) Layout(LaunchApp app, Func<string, string?> environment)
    {
        string Env(string name) => environment(name) ?? "";
        return app switch
        {
            LaunchApp.Moonlight => ("Moonlight.exe", [
                Path.Combine(Env("ProgramFiles"), "Moonlight Game Streaming", "Moonlight.exe"),
            ]),
            LaunchApp.ChiakiNg => ("chiaki.exe", [
                Path.Combine(Env("LocalAppData"), "Programs", "chiaki-ng", "chiaki.exe"),
                Path.Combine(Env("ProgramFiles"), "chiaki-ng", "chiaki.exe"),
            ]),
            LaunchApp.RustDesk => ("rustdesk.exe", [
                Path.Combine(Env("ProgramFiles"), "RustDesk", "rustdesk.exe"),
                Path.Combine(Env("LocalAppData"), "Programs", "RustDesk", "rustdesk.exe"),
            ]),
            LaunchApp.PxPlay => ("PXPlay.exe", [
                Path.Combine(Env("LocalAppData"), "Programs", "PXPlay", "PXPlay.exe"),
                Path.Combine(Env("ProgramFiles"), "PXPlay", "PXPlay.exe"),
            ]),
            // Orbit Play's per-user setup (Inno) writes no App Paths entry: its own "Orbit Play\Orbit Play" folder,
            // then a zip-style folder below it.
            LaunchApp.OrbitPlay => ("OrbitPlay.exe", [
                Path.Combine(Env("LocalAppData"), "Programs", "Orbit Play", "Orbit Play", "OrbitPlay.exe"),
                Path.Combine(Env("LocalAppData"), "Programs", "Orbit Play", "OrbitPlay.exe"),
            ]),
            LaunchApp.PsRemotePlay => ("RemotePlay.exe", [
                Path.Combine(Env("ProgramFiles(x86)"), "Sony", "PS Remote Play", "RemotePlay.exe"),
                Path.Combine(Env("ProgramFiles"), "Sony", "PS Remote Play", "RemotePlay.exe"),
            ]),
            _ => ("", []),
        };
    }

    public void Launch(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private static string? AppPath(string exe)
    {
        if (!OperatingSystem.IsWindows() || exe.Length == 0) return null;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }
}
