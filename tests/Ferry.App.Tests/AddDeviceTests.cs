using System.Net;
using System.Net.Sockets;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.App.Views;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Pairing;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public sealed class AddDeviceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeFirewall : IFirewall
    {
        public FirewallState State { get; set; } = FirewallState.Open;
        public int Asked { get; private set; }
        public FirewallState Read() => State;
        public Task<bool> AllowAsync() { Asked++; State = FirewallState.Open; return Task.FromResult(true); }
    }

    /// <summary>One made-up PC: its own stores, servers on loopback, a panel.</summary>
    private sealed class Pc : IAsyncDisposable
    {
        private readonly TempDir _dir = new();
        public RecordingDispatcher Ui { get; } = new();
        public ManualTicker Ticker { get; } = new();
        public FakeDialogs Dialogs { get; } = new();
        public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
        public FakeFirewall Firewall { get; } = new();
        public UserStore Users { get; }
        public SiteStore Sites { get; }
        public ServerViewModel Server { get; }
        public RemoteScreenViewModel Screen { get; }
        public PairingContext Context { get; }
        public AddDeviceViewModel Panel { get; }
        public int Paired { get; private set; }

        public Pc(string name, LanDiscovery? discovery = null)
        {
            var paths = new AppPaths(_dir.Combine("Ferry"));
            Directory.CreateDirectory(paths.Root);
            var settings = new AppSettings();
            settings.Server.Port = 0;
            var secrets = new InMemorySecretStore();
            Users = new UserStore(paths.Users);
            Users.AddOrUpdate("ali", "x", Directory.CreateDirectory(_dir.Combine("share")).FullName, false);
            Sites = new SiteStore(paths.Sites, secrets);
            Server = new ServerViewModel(paths, () => settings, _ => { }, Users, Ui, Dialogs)
            {
                ConfigureOptions = o => { o.BindAddress = IPAddress.Loopback; o.Port = 0; },
            };
            Screen = new RemoteScreenViewModel(paths, () => settings, _ => { }, Users, Ui, Dialogs, new NoLog(), () => new FakeScreenSource())
            {
                ConfigureOptions = o => { o.BindAddress = IPAddress.Loopback; o.Port = 0; },
            };
            var key = DeviceIdentity.LoadOrCreate(secrets);
            Context = new PairingContext
            {
                Name = () => name, Users = Users, Allowed = Screen.Allowed, Paired = new PairedDevices(paths.Paired, Users, Screen.Allowed), Sites = Sites,
                Key = () => key, Certificate = () => CertificateProvider.LoadOrCreate(paths.Certificate), Discovery = discovery, Firewall = Firewall, Time = Time,
                Addresses = () => [IPAddress.Parse("192.168.1.20")],
                ConfigureHost = o => { o.BindAddress = IPAddress.Loopback; o.Port = 0; },
            };
            Panel = new AddDeviceViewModel(Context, Server, Screen, Ui, Dialogs, Ticker, () => Paired++);
        }

        public async ValueTask DisposeAsync()
        {
            await Panel.DisposeAsync();
            await Server.DisposeAsync();
            await Screen.DisposeAsync();
            _dir.Dispose();
        }
    }

    private sealed class NoLog : ILog
    {
        public void Info(string message) { }
        public void Error(string message, Exception? e = null) { }
    }

    private static async Task UntilAsync(Func<bool> done, params Pc[] pcs)
    {
        for (var i = 0; i < 500; i++)
        {
            foreach (var p in pcs) p.Ui.RunAll();
            if (done()) return;
            await Task.Delay(20, Ct);
        }
        Assert.Fail("Not reached: " + string.Join(" / ", pcs.Select(p => $"{p.Panel.Step} \"{p.Panel.Message}\" [{p.Panel.Note}]")));
    }

    private static async Task<bool> IsOpenAsync(int port)
    {
        using var tcp = new TcpClient();
        try { await tcp.ConnectAsync(IPAddress.Loopback, port, Ct); return true; }
        catch (SocketException) { return false; }
    }

    [Fact]
    public async Task The_port_is_open_only_while_the_panel_is()
    {
        var pc = new Pc("Desk");
        Assert.Null(pc.Panel.Host);
        await pc.Panel.StartAsync();
        var port = pc.Panel.Host!.Port;
        Assert.Equal(AddDeviceStep.Waiting, pc.Panel.Step);
        Assert.True(await IsOpenAsync(port));
        await pc.Panel.DisposeAsync();
        Assert.False(await IsOpenAsync(port));
        await pc.Panel.StartAsync(); // a late click on a closed panel
        Assert.Null(pc.Panel.Host);
        await pc.DisposeAsync();
    }

    [Fact]
    public async Task Counts_down_and_closes_by_itself()
    {
        await using var pc = new Pc("Desk");
        await pc.Panel.StartAsync();
        Assert.Equal("Closes in 5:00", pc.Panel.ClosesText);
        pc.Time.Advance(TimeSpan.FromSeconds(28));
        pc.Ticker.Fire();
        Assert.Equal("Closes in 4:32", pc.Panel.ClosesText);
        var port = pc.Panel.Host!.Port;
        pc.Time.Advance(TimeSpan.FromMinutes(5));
        await UntilAsync(() => pc.Panel.IsEnded, pc);
        Assert.Contains("Time is up", pc.Panel.Message);
        Assert.False(await IsOpenAsync(port));
        await pc.Panel.StartCommand.ExecuteAsync(null);
        Assert.True(pc.Panel.IsWaiting);
    }

    [Fact]
    public async Task The_code_reads_back_as_the_invite()
    {
        await using var pc = new Pc("Desk & Co");
        await pc.Panel.StartAsync();
        Assert.Equal(pc.Panel.Host!.Invite!.ToText(), QrCode.Decode(Draw(pc.Panel.Code!, 5, out var size), size, size));
        Assert.Null(QrCode.Decode(new byte[100 * 100], 100, 100));
        Assert.Null(QrCode.Decode([], 100, 100));
    }

    private static byte[] Draw(bool[,] code, int scale, out int size)
    {
        var rows = code.GetLength(0);
        size = (rows + 8) * scale;
        var grey = new byte[size * size];
        Array.Fill(grey, (byte)255);
        for (var y = 0; y < rows * scale; y++)
            for (var x = 0; x < rows * scale; x++)
                if (code[y / scale, x / scale]) grey[(y + 4 * scale) * size + x + 4 * scale] = 0;
        return grey;
    }

    [Fact]
    public async Task Two_pcs_pair_by_number_and_both_can_connect()
    {
        await using var desk = new Pc("Desk");
        await using var rig = new Pc("Rig");
        foreach (var pc in new[] { desk, rig })
        {
            await pc.Server.StartForPairingAsync();
            await pc.Screen.StartForPairingAsync();
            await UntilAsync(() => pc.Screen.IsListening, pc);
            await pc.Panel.StartAsync();
        }
        var rigPort = rig.Panel.Host!.Port;
        var join = rig.Panel.JoinCommand.ExecuteAsync(new NearbyPc("Desk", IPAddress.Loopback, desk.Panel.Host!.Port, false));
        await UntilAsync(() => desk.Panel.IsNumber && rig.Panel.IsTypeNumber, desk, rig);
        Assert.False(await IsOpenAsync(rigPort)); // it joins now, so it no longer hosts
        Assert.Contains("Rig", desk.Panel.Message);
        Assert.Contains("Desk", rig.Panel.Message);

        var number = desk.Panel.Number;
        rig.Panel.TypedNumber = "12";
        Assert.False(rig.Panel.SubmitNumberCommand.CanExecute(null));
        rig.Panel.TypedNumber = number == "000 000" ? "111111" : "000000";
        rig.Panel.SubmitNumberCommand.Execute(null);
        await UntilAsync(() => rig.Panel.IsTypeNumber && rig.Panel.HasNote, desk, rig); // a slip can be corrected
        Assert.Empty(rig.Sites.Sites);
        rig.Panel.TypedNumber = number;
        rig.Panel.SubmitNumberCommand.Execute(null);
        await UntilAsync(() => desk.Panel.IsApprove, desk, rig);
        Assert.Contains("press Allow on Desk", rig.Panel.Message);
        Assert.Contains("send, get and delete files", desk.Panel.Message);
        Assert.StartsWith($"Did you just type {number} on Rig? Press Allow only then.", desk.Panel.Message);
        Assert.Single(desk.Users.Users); // nothing given before Allow
        desk.Panel.AllowCommand.Execute(null);
        await UntilAsync(() => desk.Panel.IsDone && rig.Panel.IsDone, desk, rig);
        await join;

        var onRig = Assert.Single(rig.Sites.Sites);
        Assert.Equal("Desk", onRig.Name);
        Assert.Equal("Rig", Assert.Single(desk.Sites.Sites).Name);
        Assert.Equal((1, 1), (desk.Paired, rig.Paired));
        Assert.True(desk.Context.Paired.HasFiles(desk.Context.Paired.Devices[0].DeviceId));
        // Loopback is not an address devices are given, but it is the one that answered here.
        await rig.Panel.Working.WaitAsync(TimeSpan.FromSeconds(25), Ct);
        await desk.Panel.Working.WaitAsync(TimeSpan.FromSeconds(25), Ct);
        Assert.Equal("Desk answers on this network.", rig.Panel.Note);
        Assert.Equal("Rig answers on this network.", desk.Panel.Note);
    }

    [Fact]
    public async Task A_device_that_scanned_the_code_is_told_apart_from_one_that_only_asked()
    {
        await using var desk = new Pc("Desk");
        await using var rig = new Pc("Pixel");
        await desk.Panel.StartAsync();
        var invite = desk.Panel.Host!.Invite! with { Addresses = [IPAddress.Loopback] };
        var give = rig.Context.Desk(() => new PairingOffer(null, 1, null), (_, _) => Task.FromResult(true));
        var join = Task.Run(() => rig.Context.Joiner(give).JoinByInviteAsync(invite, Ct), Ct);
        await UntilAsync(() => desk.Panel.IsApprove, desk);
        Assert.StartsWith("Pixel (PC) scanned this code and wants to pair with this PC.", desk.Panel.Message);
        desk.Panel.DenyCommand.Execute(null);
        await Assert.ThrowsAsync<PairingException>(() => join);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deny_or_not_mine_leaves_nothing_and_the_code_stays(bool atNumber)
    {
        await using var desk = new Pc("Desk");
        await using var rig = new Pc("Rig");
        await desk.Panel.StartAsync();
        await rig.Panel.StartAsync();
        var join = rig.Panel.JoinCommand.ExecuteAsync(new NearbyPc("Desk", IPAddress.Loopback, desk.Panel.Host!.Port, false));
        await UntilAsync(() => desk.Panel.IsNumber && rig.Panel.IsTypeNumber, desk, rig);
        if (atNumber)
        {
            desk.Panel.RefuseCommand.Execute(null);
            await UntilAsync(() => desk.Panel.IsWaiting, desk, rig);
        }
        rig.Panel.TypedNumber = desk.Panel.Number;
        rig.Panel.SubmitNumberCommand.Execute(null);
        if (!atNumber)
        {
            await UntilAsync(() => desk.Panel.IsApprove, desk, rig);
            desk.Panel.DenyCommand.Execute(null);
        }
        await UntilAsync(() => rig.Panel.IsEnded && desk.Panel.IsWaiting, desk, rig);
        await join;
        Assert.True(desk.Panel.HasNote);
        Assert.NotNull(desk.Panel.Code);
        foreach (var pc in new[] { desk, rig })
        {
            Assert.Empty(pc.Sites.Sites);
            Assert.Single(pc.Users.Users);
            Assert.Empty(pc.Screen.Allowed.Devices);
            Assert.Empty(pc.Context.Paired.Devices);
        }
    }

    [Fact]
    public async Task Offers_to_turn_on_what_is_ticked_and_never_does_it_alone()
    {
        await using var pc = new Pc("Desk");
        pc.Firewall.State = FirewallState.Blocked;
        await pc.Panel.StartAsync();
        Assert.False(pc.Server.IsRunning);
        Assert.Equal(ScreenMode.Off, pc.Screen.Mode);
        PcFindingRow? Row(PcFix fix) => pc.Panel.Check.FirstOrDefault(r => r.Fix == fix);
        Assert.NotNull(Row(PcFix.StartScreen));

        await Row(PcFix.AllowFirewall)!.FixCommand.ExecuteAsync(PcFix.AllowFirewall);
        Assert.Equal(1, pc.Firewall.Asked);
        Assert.Null(Row(PcFix.AllowFirewall));
        await Row(PcFix.StartFiles)!.FixCommand.ExecuteAsync(PcFix.StartFiles);
        Assert.True(pc.Server is { IsRunning: true, StartWithApp: true });
        await Row(PcFix.StartScreen)!.FixCommand.ExecuteAsync(PcFix.StartScreen);
        await UntilAsync(() => Row(PcFix.StartScreen) == null, pc);
        Assert.Equal(ScreenMode.OnlyAllowedDevices, pc.Screen.Mode);

        await pc.Server.StopCommand.ExecuteAsync(null);
        await UntilAsync(() => Row(PcFix.StartFiles) != null, pc);
        pc.Panel.GiveFiles = false; // not asked for: not in the way
        await UntilAsync(() => Row(PcFix.StartFiles) == null, pc);
    }

    [Fact]
    public async Task A_folder_that_may_not_be_shared_is_refused()
    {
        await using var pc = new Pc("Desk");
        var before = pc.Panel.Folder;
        pc.Dialogs.FolderAnswer = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        await pc.Panel.ChangeFolderCommand.ExecuteAsync(null);
        Assert.Equal(before, pc.Panel.Folder);
        Assert.Single(pc.Dialogs.Errors);
    }

    [Fact]
    public async Task The_first_device_can_be_paired_without_any_account()
    {
        await using var pc = new Pc("Desk");
        pc.Users.Remove("ali");
        await pc.Server.StartCommand.ExecuteAsync(null);
        Assert.False(pc.Server.IsRunning); // the Server page still asks for a user
        await pc.Server.StartForPairingAsync();
        Assert.True(pc.Server.IsRunning);
    }

    /// <summary>Two ends of one made-up network.</summary>
    private sealed class Wire : IMdnsTransport
    {
        private readonly List<Wire> _all;
        public Wire(List<Wire> all) { _all = all; all.Add(this); }
        public event Action<ReceivedPacket>? Received;
        public void Send(byte[] data, IPEndPoint? to = null)
        {
            foreach (var w in _all.Where(w => w != this).ToList()) w.Received?.Invoke(new ReceivedPacket(data, new IPEndPoint(IPAddress.Loopback, 5353)));
        }
        public void Dispose() => _all.Remove(this);
    }

    [Fact]
    public async Task Lists_only_pcs_with_the_panel_open()
    {
        List<Wire> net = [];
        LanDiscovery On(string name, string ip) => new(LanDiscovery.Advertisement(name, [IPAddress.Parse(ip)], 2121, 0, name + "-id"), transport: () => new Wire(net));
        using var a = On("Desk", "192.168.1.20");
        using var b = On("Rig", "192.168.1.30");
        a.Start();
        b.Start();
        await using var desk = new Pc("Desk", a);
        await using var rig = new Pc("Rig", b);
        await desk.Panel.StartAsync();
        desk.Ui.RunAll();
        Assert.Single(a.Hosts); // it is there, but not open for pairing
        Assert.Empty(desk.Panel.Nearby);

        var vanished = false;
        a.Changed += () => vanished |= a.Hosts.Count == 0;
        await rig.Panel.StartAsync();
        desk.Ui.RunAll();
        var row = Assert.Single(desk.Panel.Nearby);
        Assert.Equal(("Rig", IPAddress.Parse("192.168.1.30"), rig.Panel.Host!.Port), (row.Name, row.Address, row.Port));
        await rig.Panel.DisposeAsync();
        desk.Ui.RunAll();
        Assert.Empty(desk.Panel.Nearby);
        Assert.False(vanished); // opening and closing the panel never looks like the PC went away
    }

    [Fact]
    public async Task Remove_takes_the_access_back()
    {
        await using var pc = new Pc("Desk");
        byte[] key = DeviceIdentity.LoadOrCreate(new InMemorySecretStore()).PublicKey;
        var peer = new PairingPeer(DeviceId.Of(key), "Pixel", SiteKind.Phone, key, IPAddress.Parse("192.168.1.40"));
        await pc.Context.Desk(() => new PairingOffer(pc.Panel.Folder, 2121, 2122), (_, _) => Task.FromResult(true)).GrantAsync(peer, Ct);
        var list = new PairedDevicesViewModel(pc.Context, pc.Dialogs, pc.Ui);
        var row = Assert.Single(list.Devices);
        Assert.StartsWith("Files and screen", row.Detail);
        pc.Ui.RunAll();
        Assert.Equal(2, pc.Server.Users.Count); // the Server page shows the account too

        pc.Dialogs.ConfirmAnswer = false;
        await list.RemoveCommand.ExecuteAsync(row);
        Assert.Equal(2, pc.Users.Users.Count);
        pc.Dialogs.ConfirmAnswer = true;
        await list.RemoveCommand.ExecuteAsync(row);
        pc.Ui.RunAll();
        Assert.Empty(list.Devices);
        Assert.Single(pc.Users.Users);
        Assert.Empty(pc.Screen.Allowed.Devices);
    }

    [AvaloniaFact]
    public async Task Render_panel()
    {
        await using var pc = new Pc("FERRY-PC");
        pc.Firewall.State = FirewallState.NoRule;
        await pc.Panel.StartAsync();
        pc.Panel.Nearby.Add(new NearbyPc("Rig 4090", IPAddress.Parse("192.168.1.30"), 2123, false));
        typeof(AddDeviceViewModel).GetProperty(nameof(AddDeviceViewModel.Folder))!.SetValue(pc.Panel, @"D:\Ferry"); // never a real path
        var dir = Environment.GetEnvironmentVariable("FERRY_SCREENSHOTS");
        var app = Avalonia.Application.Current!;
        var before = app.RequestedThemeVariant;
        try
        {
            foreach (var (theme, scale, name) in new[] { (ThemeVariant.Dark, 1.0, "add-device"), (ThemeVariant.Light, 1.5, "add-device-light-150") })
            {
                app.RequestedThemeVariant = theme;
                Shoot(name, scale);
            }
            app.RequestedThemeVariant = ThemeVariant.Dark;
            typeof(AddDeviceViewModel).GetProperty(nameof(AddDeviceViewModel.Number))!.SetValue(pc.Panel, "402 719");
            typeof(AddDeviceViewModel).GetProperty(nameof(AddDeviceViewModel.Message))!.SetValue(pc.Panel, "Rig 4090 wants to pair. Type this number on it:");
            typeof(AddDeviceViewModel).GetProperty(nameof(AddDeviceViewModel.Step))!.SetValue(pc.Panel, AddDeviceStep.Number);
            Shoot("add-device-number", 1);
        }
        finally { app.RequestedThemeVariant = before; }

        void Shoot(string name, double scale)
        {
            var w = new AddDeviceWindow { DataContext = pc.Panel };
            w.SetRenderScaling(scale);
            w.Show();
            for (var i = 0; i < 10; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            if (!string.IsNullOrEmpty(dir)) frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            w.Close();
        }
    }
}
