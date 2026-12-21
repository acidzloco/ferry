using System.Diagnostics;
using Microsoft.Win32;

namespace Ferry.App.Services;

/// <summary>Apps Ferry can start for "Play". Ferry never bundles or downloads them.</summary>
public enum LaunchApp { Moonlight, ChiakiNg, PsRemotePlay, RustDesk, PxPlay }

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
        var (exe, folders) = app switch
        {
            LaunchApp.Moonlight => ("Moonlight.exe", new[]
            {
                Path.Combine(Env("ProgramFiles"), "Moonlight Game Streaming", "Moonlight.exe"),
            }),
            LaunchApp.ChiakiNg => ("chiaki.exe", new[]
            {
                Path.Combine(Env("LocalAppData"), "Programs", "chiaki-ng", "chiaki.exe"),
                Path.Combine(Env("ProgramFiles"), "chiaki-ng", "chiaki.exe"),
            }),
            LaunchApp.RustDesk => ("rustdesk.exe", new[]
            {
                Path.Combine(Env("ProgramFiles"), "RustDesk", "rustdesk.exe"),
                Path.Combine(Env("LocalAppData"), "Programs", "RustDesk", "rustdesk.exe"),
            }),
            LaunchApp.PxPlay => ("PXPlay.exe", new[]
            {
                Path.Combine(Env("LocalAppData"), "Programs", "PXPlay", "PXPlay.exe"),
                Path.Combine(Env("ProgramFiles"), "PXPlay", "PXPlay.exe"),
            }),
            _ => ("RemotePlay.exe", new[]
            {
                Path.Combine(Env("ProgramFiles(x86)"), "Sony", "PS Remote Play", "RemotePlay.exe"),
                Path.Combine(Env("ProgramFiles"), "Sony", "PS Remote Play", "RemotePlay.exe"),
            }),
        };
        return AppPath(exe) ?? folders.FirstOrDefault(File.Exists);
    }

    public void Launch(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    private static string? AppPath(string exe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }
}
