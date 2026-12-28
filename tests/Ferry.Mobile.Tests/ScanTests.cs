using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ferry.App.Services;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Storage;
using Ferry.Core.Tests.TestUtil;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;

namespace Ferry.Mobile.Tests;

/// <summary>"Scan to pair a PC": camera frame to code to a finished pairing, and when the camera must be off.</summary>
public class ScanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly GrantedTree Folder = new("t1", FakeSafDocuments.Tree, "Download");

    private static PairingInvite Invite(string name = "Desk PC") =>
        new(name, [IPAddress.Parse("192.168.1.20")], 2123, CertificateProvider.FormatFingerprint(new byte[32]), PairingInvite.NewToken());

    /// <summary>A made-up PC with "Add device" open, on loopback.</summary>
    private sealed class Pc : IAsyncDisposable
    {
        private readonly TempDir _dir = new();
        public UserStore Users { get; }
        public AllowedDevices Allowed { get; }
        public SiteStore Sites { get; }
        public PairingHost Host { get; }
        public bool Answer { get; init; } = true;

        public Pc()
        {
            var secrets = new InMemorySecretStore();
            Users = new UserStore(_dir.Combine("users.json"));
            Allowed = new AllowedDevices(_dir.Combine("allowed.json"));
            Sites = new SiteStore(_dir.Combine("sites.json"), secrets);
            var key = DeviceIdentity.LoadOrCreate(secrets);
            var folder = Directory.CreateDirectory(_dir.Combine("share")).FullName;
            var context = new PairingContext
            {
                Name = () => "Desk PC", Users = Users, Allowed = Allowed, Paired = new PairedDevices(_dir.Combine("paired.json"), Users, Allowed), Sites = Sites,
                Key = () => key, Certificate = () => CertificateProvider.LoadOrCreate(_dir.Combine("cert.pfx")),
                Addresses = () => [IPAddress.Parse("192.168.1.20")],
                ConfigureHost = o => { o.BindAddress = IPAddress.Loopback; o.Port = 0; },
            };
            Host = context.Host(context.Desk(() => new PairingOffer(folder, 1, 1), (_, _) => Task.FromResult(Answer)));
        }

        public async ValueTask DisposeAsync()
        {
            await Host.StopAsync();
            _dir.Dispose();
        }
    }

    private static ScanViewModel Open(MobileComposition app)
    {
        app.SitesPage.PairCommand.Execute(null);
        var scan = Assert.IsType<ScanViewModel>(app.Shell.Overlay);
        scan.Reach = i => i with { Addresses = [IPAddress.Loopback] };
        return scan;
    }

    [AvaloniaFact]
    public void A_picture_of_the_code_stops_the_camera_and_asks_first()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var scan = Open(app);
        Assert.Equal((ScanStep.Scanning, true), (scan.Step, platform.FakeCamera.Running));
        platform.FakeCamera.Show(FakeCamera.Frame(Invite().ToText()));
        Assert.Equal((ScanStep.Confirm, "Pair with Desk PC?", false), (scan.Step, scan.Message, platform.FakeCamera.Running));
        Assert.Null(scan.Picture);
        Assert.Empty(app.Sites.Sites);
    }

    [Fact]
    public void Every_code_a_PC_draws_can_be_read()
    {
        var random = new Random(15); // among these, a few codes have a pattern the reader trips over
        for (var i = 0; i < 300; i++)
        {
            var (print, token) = (new byte[32], new byte[PairingInvite.TokenBytes]);
            random.NextBytes(print);
            random.NextBytes(token);
            var text = new PairingInvite("Desk PC", [IPAddress.Parse("192.168.1.20")], 2123, CertificateProvider.FormatFingerprint(print), token).ToText();
            var frame = FakeCamera.Frame(text);
            Assert.Equal(text, QrCode.Decode(frame.Grey, frame.Width, frame.Height));
        }
    }

    [AvaloniaTheory]
    [InlineData("https://example.com", "not from Ferry")]
    [InlineData("ferry:pair?v=9&n=x", "newer Ferry")]
    [InlineData("ferry:pair?v=1&n=x&a=8.8.8.8&p=2123&f=AA&t=AA", "damaged")]
    public void Any_other_code_keeps_the_scanner_open_and_says_why(string text, string says)
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var scan = Open(app);
        platform.FakeCamera.Show(FakeCamera.Frame(text));
        Assert.Equal((ScanStep.Scanning, true), (scan.Step, platform.FakeCamera.Running));
        Assert.Contains(says, scan.Hint);
        platform.FakeCamera.Show(FakeCamera.Frame(Invite().ToText()));
        Assert.Equal(ScanStep.Confirm, scan.Step);
    }

    [AvaloniaFact]
    public async Task A_refused_camera_offers_to_set_up_by_hand_and_can_be_asked_again()
    {
        using var platform = new FakePlatform();
        platform.FakeCamera.Allowed = false;
        var app = Ui.Compose(platform);
        var scan = Open(app);
        Assert.Equal((ScanStep.Ended, 0), (scan.Step, platform.FakeCamera.Starts));
        Assert.Contains("may not use the camera", scan.Message);
        platform.FakeCamera.Allowed = true;
        await scan.StartCommand.ExecuteAsync(null);
        Assert.True(platform.FakeCamera.Running);
        scan.ByHandCommand.Execute(null);
        Assert.False(platform.FakeCamera.Running);
        Assert.Null(app.Shell.Overlay);
        Assert.IsType<SiteEditorSheet>(app.Dialogs.Top);
    }

    [AvaloniaFact]
    public void The_camera_is_off_after_Back_and_while_Ferry_is_behind_another_app()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        Open(app);
        app.Shell.OnBackgrounded();
        Assert.False(platform.FakeCamera.Running);
        app.Shell.OnForegrounded();
        Assert.True(platform.FakeCamera.Running);
        Assert.True(app.Shell.HandleBack());
        Assert.False(platform.FakeCamera.Running);
        Assert.Null(app.Shell.Overlay);
        app.Shell.OnBackgrounded();
        app.Shell.OnForegrounded();
        Assert.False(platform.FakeCamera.Running);
    }

    [AvaloniaFact]
    public void A_camera_that_breaks_says_so()
    {
        using var platform = new FakePlatform();
        var app = Ui.Compose(platform);
        var scan = Open(app);
        platform.FakeCamera.Fail("another app is using it");
        Assert.Equal((ScanStep.Ended, false), (scan.Step, platform.FakeCamera.Running));
        Assert.Contains("another app is using it", scan.Message);
        platform.FakeCamera.Exists = false;
        app.Shell.HandleBack();
        Assert.Contains("no camera", Open(app).Message);
    }

    [AvaloniaFact]
    public async Task Pairing_saves_the_PC_and_gives_it_nothing_unless_the_phone_already_shares()
    {
        using var platform = new FakePlatform { CanShareScreen = true };
        await using var pc = new Pc();
        await pc.Host.StartAsync();
        var app = Ui.Compose(platform);
        var scan = Open(app);
        platform.FakeCamera.Show(FakeCamera.Frame(pc.Host.Invite!.ToText()));
        Assert.Equal((false, false, false), (scan.GiveFiles, scan.CanGiveFiles, scan.GiveScreen));
        await scan.PairCommand.ExecuteAsync(null);
        Assert.Equal((ScanStep.Done, "Paired with Desk PC."), (scan.Step, scan.Message));
        Assert.Equal(("Desk PC", SiteKind.PC), (Assert.Single(app.SitesPage.Sites).Name, app.Sites.Sites[0].Kind));
        Assert.Empty(app.Users.Users);
        Assert.Empty(app.SettingsPage.Paired.Devices);
        Assert.Empty(pc.Sites.Sites);
        Assert.NotNull(pc.Allowed.Find(platform.DeviceKey.PublicKey));
        Assert.Contains("Desk PC", scan.Hint);
        scan.CloseCommand.Execute(null);
        Assert.Null(app.Shell.Overlay);
    }

    [AvaloniaFact]
    public async Task A_PC_that_may_see_this_screen_gets_a_button_to_start_sharing()
    {
        using var platform = new FakePlatform { CanShareScreen = true };
        await using var pc = new Pc();
        await pc.Host.StartAsync();
        var app = Ui.Compose(platform);
        var w = Ui.Phone(app);
        var scan = Open(app);
        platform.FakeCamera.Show(FakeCamera.Frame(pc.Host.Invite!.ToText()));
        scan.GiveScreen = true;
        Assert.False(scan.CanStartScreen);
        await scan.PairCommand.ExecuteAsync(null);
        Assert.True(scan.CanStartScreen);
        Assert.Contains("cannot see this screen yet", scan.Hint);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Shot(w, "scan-done-screen.png");
        Assert.Contains("Start sharing this screen", Ui.ButtonTexts(w));
        await scan.StartScreenCommand.ExecuteAsync(null); // the owner says no to Android's prompt
        Assert.Equal(1, platform.ScreenCaptureRequests);
        Assert.True(scan.CanStartScreen);
        Assert.Contains("prompt", scan.Hint);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_phone_that_shares_a_folder_gives_the_PC_its_own_account_and_can_take_it_back()
    {
        using var platform = new FakePlatform();
        platform.FakeStorage.Trees.Add(Folder);
        await using var pc = new Pc();
        await pc.Host.StartAsync();
        var app = Ui.Compose(platform, hostPort: 0);
        app.UpdateSettings(s => s with { HostTreeKey = "t1" });
        var scan = Open(app);
        Assert.True(scan.GiveFiles);
        Assert.Contains("Download", scan.FilesText);
        platform.FakeCamera.Show(FakeCamera.Frame(pc.Host.Invite!.ToText()));
        await scan.PairCommand.ExecuteAsync(null);
        Assert.Equal(ScanStep.Done, scan.Step);
        Assert.Contains("while sharing is on", scan.Hint);
        var given = pc.Sites.Resolve(Assert.Single(pc.Sites.Sites));
        Assert.Equal("saf:t1", app.Users.Authenticate(given.User, given.Password!)!.RootPath);

        // Sharing with the owner's own account keeps the PC's, and follows a newly chosen folder.
        var other = new GrantedTree("t2", FakeSafDocuments.Tree, "Ferry");
        platform.FakeStorage.Trees.Add(other);
        Assert.True(await app.Host.StartAsync(other, "ferry", "pw123456"));
        Assert.Equal("saf:t2", app.Users.Authenticate(given.User, given.Password!)!.RootPath);
        await app.Host.StopAsync();
        Assert.Equal(2, app.Users.Users.Count);

        var remove = app.SettingsPage.Paired.RemoveCommand.ExecuteAsync(Assert.Single(app.SettingsPage.Paired.Devices));
        Assert.IsType<ConfirmSheet>(app.Dialogs.Top).YesCommand.Execute(null);
        await remove;
        Assert.Null(app.Users.Authenticate(given.User, given.Password!));
        Assert.Empty(app.SettingsPage.Paired.Devices);
    }

    [AvaloniaFact]
    public async Task Deny_on_the_PC_leaves_nothing_and_offers_another_scan()
    {
        using var platform = new FakePlatform();
        await using var pc = new Pc { Answer = false };
        await pc.Host.StartAsync();
        var app = Ui.Compose(platform);
        var scan = Open(app);
        platform.FakeCamera.Show(FakeCamera.Frame(pc.Host.Invite!.ToText()));
        await scan.PairCommand.ExecuteAsync(null);
        Assert.Equal(ScanStep.Ended, scan.Step);
        Assert.Contains("Nothing was shared", scan.Message);
        Assert.Empty(app.Sites.Sites);
        await scan.StartCommand.ExecuteAsync(null);
        Assert.Equal((ScanStep.Scanning, true), (scan.Step, platform.FakeCamera.Running));
        app.Shell.HandleBack();
    }

    [AvaloniaFact]
    public void A_damaged_account_list_does_not_keep_Ferry_from_opening()
    {
        using var platform = new FakePlatform();
        File.WriteAllText(platform.Paths.Users, "{oops");
        Assert.Empty(Ui.Compose(platform).Users.Users);
        Assert.True(File.Exists(platform.Paths.Users + ".damaged"));
    }

    [Theory]
    [InlineData(0, 2, 1, new[] { 1, 2 })]
    [InlineData(90, 1, 2, new[] { 1, 2 })]
    [InlineData(180, 2, 1, new[] { 2, 1 })]
    [InlineData(270, 1, 2, new[] { 2, 1 })]
    public void The_picture_is_turned_upright(int rotation, int width, int height, int[] greys)
    {
        var p = ScanPicture.From(new CameraFrame([1, 2], 2, 1, rotation));
        Assert.Equal((width, height), (p.Width, p.Height));
        Assert.Equal(greys, p.Pixels.Select(v => v & 0xFF));
        Assert.All(p.Pixels, v => Assert.Equal(0xFF, v >>> 24));
    }

    [AvaloniaFact]
    public async Task The_page_shows_each_step()
    {
        using var platform = new FakePlatform { CanShareScreen = true };
        platform.FakeStorage.Trees.Add(Folder);
        var app = Ui.Compose(platform);
        app.UpdateSettings(s => s with { HostTreeKey = "t1" });
        var w = Ui.Phone(app);
        Shot(w, "scan-home.png");
        Assert.Contains("Scan to pair a PC", Ui.ButtonTexts(w));
        var scan = Open(app);
        platform.FakeCamera.Show(FakeCamera.Frame("https://example.com"));
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Shot(w, "scan-camera.png");
        Assert.Contains(Ui.Texts(w), t => t.Contains("not from Ferry"));
        platform.FakeCamera.Show(FakeCamera.Frame(Invite().ToText()));
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Shot(w, "scan-confirm.png");
        Assert.Contains("Pair", Ui.ButtonTexts(w));
        Assert.Contains("Cancel", Ui.ButtonTexts(w));
        app.Shell.HandleBack();
        app.Pairing.Users.SetForDevice("X", "desk-x", "secret-secret", "saf:t1");
        app.Pairing.Paired.Put("X", new PairedDevice("X", "Desk PC", SiteKind.PC, new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc)));
        app.Shell.Tab = MobileTab.Settings;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var section = w.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PairedSection");
        section.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Shot(w, "scan-paired.png");
        Assert.Contains("Desk PC", Ui.Texts(section));
        w.Close();
        await Task.CompletedTask;
    }

    private static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("FERRY_SHOTS15") is not { Length: > 0 } dir) return;
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
