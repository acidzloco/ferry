using System.Net;
using System.Text;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.App.Tests;

/// <summary>Passwords and one-time codes never reach any file Ferry writes (logs, settings, users, sites, write log).</summary>
public class NoSecretsOnDiskTests
{
    private const string ServerPassword = "S3cret-Pass!x7";
    private const string WrongPassword = "Wr0ng-Guess!q9";

    private sealed class TrustAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    [Fact]
    public async Task A_day_of_server_and_screen_use_leaves_no_secret_in_any_file()
    {
        using var dir = new TempDir();
        using var share = new TempDir();
        var paths = new AppPaths(dir.Combine("Ferry"));
        var ct = TestContext.Current.CancellationToken;
        var services = AppServices.Create(paths, new InMemorySecretStore(), new ImmediateDispatcher(), new ManualTicker(), new FakeDialogs(), _ => { },
            screenSource: () => new FakeScreenSource());
        await services.StartAsync();
        var server = services.Main.Server!;
        var screen = services.Main.Screen!;
        string? code = null;
        try
        {
            // FTP server: a failed and a good login, a change in the shared folder.
            services.Settings.Server.Port = 0;
            server.ConfigureOptions = o => o.BindAddress = IPAddress.Loopback;
            await server.AddUserAsync("ali", ServerPassword, share.Path, false);
            await server.StartCommand.ExecuteAsync(null);
            await using (var bad = RemoteFactory.Create(new ConnectionProfile("127.0.0.1", server.ActualPort, Protocol.Ftp, "ali", WrongPassword), NeverTrust.Instance))
                await Assert.ThrowsAnyAsync<Exception>(() => bad.ConnectAsync(ct));
            await using (var good = RemoteFactory.Create(new ConnectionProfile("127.0.0.1", server.ActualPort, Protocol.Ftp, "ali", ServerPassword), NeverTrust.Instance))
            {
                await good.ConnectAsync(ct);
                await good.CreateDirectoryAsync("/baru", ct);
            }

            // Remote screen: a wrong code, then the right one-time code.
            screen.ConfigureOptions = o => { o.Port = 0; o.BindAddress = IPAddress.Loopback; };
            screen.Mode = ScreenMode.AskEveryTime;
            await Until(() => screen.IsListening, ct);
            screen.NewCodeCommand.Execute(null);
            code = screen.ShareCode!;
            Assert.False(string.IsNullOrEmpty(code));
            await using (var wrong = Viewer(screen.ActualPort))
                await Assert.ThrowsAnyAsync<Exception>(() => wrong.ConnectAsync(new ScreenCredentials(null, null, "000000" == code ? "111111" : "000000"), null, ct));
            await using (var right = Viewer(screen.ActualPort))
            {
                await right.ConnectAsync(new ScreenCredentials(null, null, code), null, ct);
                await Until(() => screen.IsSharing, ct);
            }
            await using (var byPassword = Viewer(screen.ActualPort))
                await byPassword.ConnectAsync(new ScreenCredentials("ali", ServerPassword, null), null, ct).ContinueWith(_ => { }, ct);
        }
        finally
        {
            await services.ShutdownAsync();
        }

        var files = Directory.GetFiles(paths.Root, "*", SearchOption.AllDirectories);
        Assert.Contains(files, f => f.EndsWith("ferry.log", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith("server-writes.log", StringComparison.Ordinal));
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var secret in new[] { ServerPassword, WrongPassword, code! })
            {
                Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(secret)), $"{Path.GetFileName(file)} holds a secret");
                Assert.False(Contains(bytes, Encoding.Unicode.GetBytes(secret)), $"{Path.GetFileName(file)} holds a secret (UTF-16)");
            }
        }
    }

    private static ScreenClient Viewer(int port) =>
        new("127.0.0.1", port, null, new TrustAll(), DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Test phone");

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

    private static async Task Until(Func<bool> done, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20, ct);
        }
    }
}
