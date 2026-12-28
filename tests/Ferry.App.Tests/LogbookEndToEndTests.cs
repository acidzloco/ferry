using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Logs;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.App.Tests;

/// <summary>
/// The Logbook end to end against real servers: an FTP sign-in, a refusal, an upload and a download; a viewer
/// joining and leaving and taking control; the owner's own Browse transfer under the device's name. And nothing
/// secret or local ever lands in the file.
/// </summary>
public class LogbookEndToEndTests
{
    private const string Password = "S3cret-Pass!x7";
    private const string WrongPassword = "Wr0ng-Guess!q9";

    private sealed class TrustAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    private static ScreenClient Viewer(int port) =>
        new("127.0.0.1", port, null, new TrustAll(), DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Test phone", wantControl: true);

    private static async Task UntilAsync(Func<bool> done, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_day_of_use_fills_the_logbook_and_never_a_secret()
    {
        using var dir = new TempDir();
        using var share = new TempDir();
        var paths = new AppPaths(dir.Combine("Ferry"));
        var ct = TestContext.Current.CancellationToken;
        var services = AppServices.Create(paths, new InMemorySecretStore(), new ImmediateDispatcher(), new ManualTicker(), new FakeDialogs(), _ => { },
            screenSource: () => new FakeScreenSource(), inputInjector: () => new AppRecordingInjector(), inputGuard: new AppFakeGuard());
        await services.StartAsync();
        var server = services.Main.Server!;
        var screen = services.Main.Screen!;
        string? code = null;
        try
        {
            // --- FTP: a refused sign-in, a good one, an upload and a download ---
            services.Settings.Server.Port = 0;
            server.ConfigureOptions = o => o.BindAddress = IPAddress.Loopback;
            await server.AddUserAsync("ali", Password, share.Path, false);
            await server.StartCommand.ExecuteAsync(null);
            await using (var bad = RemoteFactory.Create(new ConnectionProfile("127.0.0.1", server.ActualPort, Protocol.Ftp, "ali", WrongPassword), NeverTrust.Instance))
                await Assert.ThrowsAnyAsync<Exception>(() => bad.ConnectAsync(ct));
            await using (var good = RemoteFactory.Create(new ConnectionProfile("127.0.0.1", server.ActualPort, Protocol.Ftp, "ali", Password), NeverTrust.Instance))
            {
                await good.ConnectAsync(ct);
                await using (var up = await good.OpenWriteAsync("/notes.txt", 0, ct))
                    await up.WriteAsync("hello"u8.ToArray(), ct);
                await using var down = await good.OpenReadAsync("/notes.txt", 0, ct);
                using var copy = new MemoryStream();
                await down.CopyToAsync(copy, ct);
                Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(copy.ToArray()));
            }

            // --- Remote screen: a wrong code, the right code, control, then the viewer leaves ---
            screen.ConfigureOptions = o => { o.Port = 0; o.BindAddress = IPAddress.Loopback; };
            screen.Mode = ScreenMode.AskEveryTime;
            await UntilAsync(() => screen.IsListening);
            screen.NewCodeCommand.Execute(null);
            code = screen.ShareCode!;
            Assert.False(string.IsNullOrEmpty(code));
            await using (var wrong = Viewer(screen.ActualPort))
                await Assert.ThrowsAnyAsync<Exception>(() => wrong.ConnectAsync(new ScreenCredentials(null, null, code == "000000" ? "111111" : "000000"), null, ct));
            await using (var viewer = Viewer(screen.ActualPort))
            {
                await viewer.ConnectAsync(new ScreenCredentials(null, null, code), null, ct);
                await UntilAsync(() => screen.IsSharing);
                screen.AllowControl = true;
                await UntilAsync(() => screen.IsControlled);
                screen.AllowControl = false;
                await UntilAsync(() => !screen.IsControlled);
            }
            await UntilAsync(() => !screen.IsSharing);

            // --- the file on disk says all of it, in plain words ---
            var expect = new (LogbookKind Kind, string Text, string Device)[]
            {
                (LogbookKind.Refused, "server sign-in refused · login incorrect", "ali"),
                (LogbookKind.SignIn, "signed in to the server from 127.0.0.1", "ali"),
                (LogbookKind.File, "upload notes.txt · 5 B · done", "ali"),
                (LogbookKind.File, "download notes.txt · 5 B · done", "ali"),
                (LogbookKind.Refused, "screen refused · login failed", "Test phone"),
                (LogbookKind.Screen, "started viewing your screen from 127.0.0.1", "Test phone"),
                (LogbookKind.Control, "control given · from 127.0.0.1", "Test phone"),
                (LogbookKind.Control, "control stopped · stopped by host", "Test phone"),
                (LogbookKind.Screen, "stopped viewing · ", "Test phone"),
            };
            using var reader = new Logbook(paths.Logbook);
            await UntilAsync(() => expect.All(x => reader.Read().Any(e => e.Kind == x.Kind && e.Device == x.Device && e.Text.Contains(x.Text))));

            var written = reader.Read();
            Assert.True(written[0].TimeUtc >= written[^1].TimeUtc, "newest first");
            Assert.Contains(written, e => e.Kind == LogbookKind.Screen && e.Text.StartsWith("stopped viewing · ") && e.Text.Length > "stopped viewing · ".Length);
            var upEntry = written.First(e => e.Kind == LogbookKind.File && e.Upload == true);
            Assert.Equal("notes.txt", upEntry.Name);
            Assert.Equal(5, upEntry.Bytes);
            Assert.True(upEntry.Ok);
            var downEntry = written.First(e => e.Kind == LogbookKind.File && e.Upload == false);
            Assert.Equal("notes.txt", downEntry.Name);
            Assert.Equal(5, downEntry.Bytes);
            Assert.True(downEntry.Ok);

            // --- no secret and no folder on this PC ever reaches the file ---
            var text = File.ReadAllText(paths.Logbook);
            Assert.DoesNotContain(Password, text);
            Assert.DoesNotContain(WrongPassword, text);
            Assert.DoesNotContain(code, text);
            Assert.DoesNotContain(share.Path, text);
        }
        finally
        {
            await services.ShutdownAsync();
        }
    }

    [Fact]
    public async Task A_transfer_from_browse_is_logged_under_the_devices_name()
    {
        using var dir = new TempDir();
        await using var remote = await LocalServer.StartAsync();
        var paths = new AppPaths(dir.Combine("Ferry"));
        var secrets = new InMemorySecretStore();
        var sites = new SiteStore(paths.Sites, secrets);
        sites.Save("My server", remote.Profile());
        var services = AppServices.Create(paths, secrets, new ImmediateDispatcher(), new ManualTicker(), new FakeDialogs(), _ => { });
        await services.StartAsync();
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var browse = services.Main.Browse!;
            await browse.ConnectSiteAsync(sites.Sites.Single());
            Assert.True(browse.Connection.IsConnected, "browse should be connected to the test server");
            var local = dir.Combine("drop.bin");
            File.WriteAllBytes(local, new byte[7]);
            var queue = browse.Connection.Queue!;
            queue.EnqueueUpload(local, "/drop.bin");
            await queue.WhenIdleAsync(ct);
            Assert.Equal(7, new FileInfo(remote.Root.Combine("drop.bin")).Length);

            using var reader = new Logbook(paths.Logbook);
            await UntilAsync(() => reader.Read().Any(e => e.Kind == LogbookKind.File && e.Device == "My server"));
            var entry = reader.Read().First(e => e.Kind == LogbookKind.File);
            Assert.Equal("My server", entry.Device);
            Assert.Equal("upload drop.bin · 7 B · done", entry.Text);
            Assert.Equal("drop.bin", entry.Name);
            Assert.Equal(7, entry.Bytes);
            Assert.True(entry.Upload);
            Assert.True(entry.Ok);
        }
        finally
        {
            await services.ShutdownAsync();
        }
    }

    [Fact]
    public async Task A_finished_connection_lets_its_watched_queue_go()
    {
        using var dir = new TempDir();
        await using var remote = await LocalServer.StartAsync();
        var paths = new AppPaths(dir.Combine("Ferry"));
        var sites = new SiteStore(paths.Sites, new InMemorySecretStore());
        var dialogs = new FakeDialogs();
        var settings = new AppSettings();
        using var logbook = new Logbook(paths.Logbook);
        var recorder = new LogbookRecorder(logbook);

        var (connection, queue) = await ConnectWatchAndDisconnectAsync(recorder, sites, dialogs, settings, remote.Profile());
        for (var i = 0; i < 20 && (connection.IsAlive || queue.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.False(queue.IsAlive, "the watched queue was kept alive after its connection ended");
        Assert.False(connection.IsAlive, "the connection was kept alive by the Logbook");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Connection, WeakReference Queue)> ConnectWatchAndDisconnectAsync(
        LogbookRecorder recorder, SiteStore sites, FakeDialogs dialogs, AppSettings settings, ConnectionProfile profile)
    {
        var connection = new ConnectionViewModel(sites, dialogs, () => settings);
        Assert.True(await connection.ConnectAsync(profile, null, TestContext.Current.CancellationToken));
        var queue = connection.Queue!;
        recorder.Watch(connection, _ => "Test server");
        var weakConnection = new WeakReference(connection);
        var weakQueue = new WeakReference(queue);
        await connection.DisconnectAsync();
        return (weakConnection, weakQueue);
    }
}
