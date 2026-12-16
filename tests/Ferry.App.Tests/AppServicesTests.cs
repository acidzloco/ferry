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

    [AvaloniaFact]
    public async Task Shutdown_does_not_throw_when_settings_file_is_locked()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        await services.StartAsync();
        var settingsFile = services.Paths.Settings;
        File.WriteAllText(settingsFile, "{}");
        using (new FileStream(settingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await services.ShutdownAsync();
        Assert.Contains("save", File.ReadAllText(Path.Combine(services.Paths.Logs, "ferry.log")), StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Shutdown_respects_budget_when_a_step_hangs()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        await services.StartAsync();
        services.ExtraShutdownStep = () => new TaskCompletionSource().Task;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await services.ShutdownAsync(TimeSpan.FromMilliseconds(300));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
    }

    [AvaloniaFact]
    public async Task Session_end_saves_settings_and_stops_server()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        services.Settings.Server.Port = 0;
        services.Main.Server!.ConfigureOptions = o => o.BindAddress = System.Net.IPAddress.Loopback;
        await services.Main.Server!.AddUserAsync("ali", "rahsia123", dir.Path, false);
        await services.StartAsync();
        await services.Main.Server.StartCommand.ExecuteAsync(null);
        Assert.True(services.Main.Server.IsRunning);
        var port = services.Main.Server.ActualPort;
        await services.Main.Browse!.Local.NavigateAsync(dir.Path);

        services.ShutdownForSessionEnd();

        Assert.False(services.Main.Server.IsRunning);
        Assert.Contains(dir.Path.Replace("\\", "\\\\"), File.ReadAllText(services.Paths.Settings));
        using var probe = new System.Net.Sockets.TcpClient();
        await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => probe.ConnectAsync(System.Net.IPAddress.Loopback, port, TestContext.Current.CancellationToken).AsTask());
    }

    [AvaloniaFact]
    public async Task Tray_launch_starts_server_when_user_exists_and_keeps_window_hidden()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        services.Settings.Server.Port = 0;
        services.Settings.Server.StartWithApp = false; // tray launch starts it anyway
        services.Main.Server!.ConfigureOptions = o => o.BindAddress = System.Net.IPAddress.Loopback;
        await services.Main.Server!.AddUserAsync("ali", "rahsia123", dir.Path, false);
        var show = await services.StartAsync(trayLaunch: true);
        Assert.False(show);
        Assert.True(services.Main.Server.IsRunning);
        await services.ShutdownAsync();
    }

    [AvaloniaFact]
    public async Task Tray_launch_without_users_shows_window()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        Assert.True(await services.StartAsync(trayLaunch: true));
        Assert.False(services.Main.Server!.IsRunning);
        await services.ShutdownAsync();
    }

    [AvaloniaFact]
    public async Task Start_self_heals_the_startup_registration()
    {
        using var dir = new TempDir();
        var applied = new List<bool>();
        var services = AppServices.Create(new AppPaths(dir.Combine("Ferry")), new InMemorySecretStore(), new RecordingDispatcher(), new ManualTicker(), new FakeDialogs(), _ => { },
            startup: new RecordingStartup(applied));
        services.Settings.StartWithWindows = true;
        await services.StartAsync();
        Assert.Equal([true], applied);
        await services.ShutdownAsync();
    }

    private sealed class RecordingStartup(List<bool> applied) : IStartupRegistration
    {
        public bool IsRegistered => false;
        public void Apply(bool enabled) => applied.Add(enabled);
    }

    [AvaloniaFact]
    public async Task Tray_launch_without_users_opens_server_page_with_the_reason()
    {
        using var dir = new TempDir();
        var services = Create(dir);
        Assert.True(await services.StartAsync(trayLaunch: true));
        Assert.Same(services.Main.Pages[1], services.Main.SelectedPage);
        Assert.Contains("Add a user", services.Main.Server!.Error);
        await services.ShutdownAsync();
    }

    [AvaloniaFact]
    public void Startup_runs_once_even_when_the_window_is_shown_again()
    {
        var w = new Avalonia.Controls.Window();
        var runs = 0;
        WindowHooks.OnFirstOpen(w, () => { runs++; return Task.CompletedTask; });
        w.Show();
        w.Hide();
        w.Show();
        w.Hide();
        w.Show();
        Assert.Equal(1, runs);
        w.Close();
    }

    [Fact]
    public void Activation_before_the_app_is_ready_is_remembered_not_dispatched()
    {
        Assert.False(App.RequestShow()); // tests never run App.Run, so no window is registered
        Assert.True(App.ShowPending);
    }
}
