using Avalonia.Headless.XUnit;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.Views;
using Ferry.Core.Sites;

namespace Ferry.App.Tests;

public class AppServicesTests
{
    private static AppServices Create(TempDir dir) =>
        AppServices.Create(new AppPaths(dir.Combine("Ferry")), new InMemorySecretStore(), new RecordingDispatcher(), new ManualTicker(), new FakeDialogs(), _ => { });

    [AvaloniaFact]
    public async Task Builds_from_temp_paths_and_shows_main_window()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        var w = new MainWindow { DataContext = services.Main };
        w.Show();
        await services.StartAsync();
        Assert.False(services.Main.Server!.IsRunning);
        Assert.NotEqual("", services.Main.Browse!.Local.Path); // opened a starting folder
        await services.ShutdownAsync();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Shutdown_remembers_local_folder()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        await services.StartAsync();
        await services.Main.Browse!.Local.NavigateAsync(dir.Path);
        await services.ShutdownAsync();

        var again = Create(dir);
        await again.StartAsync();
        Assert.Equal(dir.Path, again.Main.Browse!.Local.Path);
        await again.ShutdownAsync();
    }

    [AvaloniaFact]
    public async Task Server_autostarts_when_asked()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        services.Settings.Server.Port = 0;
        services.Settings.Server.StartWithApp = true;
        services.Main.Server!.ConfigureOptions = o => o.BindAddress = System.Net.IPAddress.Loopback;
        await services.Main.Server!.AddUserAsync("ali", "rahsia123", dir.Path, false);
        await services.StartAsync();
        Assert.True(services.Main.Server.IsRunning);
        await services.ShutdownAsync();
        Assert.False(services.Main.Server.IsRunning);
    }

    [AvaloniaFact]
    public async Task Damaged_sites_and_users_files_do_not_stop_the_app()
    {
        using var dir = new TempDir();
        var root = dir.Combine("Ferry");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "sites.json"), "{ broken");
        File.WriteAllText(Path.Combine(root, "users.json"), "[ broken");
        var services = Create(dir);
        Assert.Empty(services.Main.Sites!.Sites);
        Assert.Empty(services.Main.Server!.Users);
        Assert.True(File.Exists(Path.Combine(root, "sites.json.bad")));
        Assert.True(File.Exists(Path.Combine(root, "users.json.bad")));
        await services.ShutdownAsync();
    }
}
