using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.XUnit;
using Ferry.Core.Discovery;
using Ferry.Core.Server;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;

namespace Ferry.Mobile.Tests;

/// <summary>"Share this phone's screen" (Phase 1, view only): needs the phone account and the system consent; announces the
/// screen port; off again on Stop with a goodbye on the LAN.</summary>
public class PhoneScreenHostTests
{
    private sealed class FakeSource : IScreenSource
    {
        public VideoConfig Start(ScreenScope scope, int maxBitrate) => new("h264", 640, 360, 30, maxBitrate);
        public ValueTask<EncodedFrame?> NextAsync(CancellationToken ct) =>
            ValueTask.FromResult<EncodedFrame?>(new EncodedFrame(0, true, new byte[] { 0, 0, 0, 1, 0x65 }));
        public void RequestKeyframe() { }
        public void SetBitrate(int bps) { }
        public void Stop() { }
    }

    private sealed class FakeTransport : IMdnsTransport
    {
        public readonly List<byte[]> Sent = [];
        public event Action<ReceivedPacket>? Received;

        public void Send(byte[] packet, IPEndPoint? to = null)
        {
            lock (Sent) Sent.Add(packet);
        }

        public List<MdnsMessage> Parsed()
        {
            lock (Sent)
            {
                var list = new List<MdnsMessage>();
                foreach (var b in Sent)
                {
                    Assert.True(MdnsMessage.TryParse(b, out var m));
                    list.Add(m);
                }
                return list;
            }
        }

        public void Dispose() { }
        public void Feed(byte[] packet) => Received?.Invoke(new ReceivedPacket(packet));
    }

    private static void MakeAccount(FakePlatform platform, MobileComposition? app = null) =>
        (app?.Users ?? new UserStore(platform.Paths.Users)).AddOrUpdate("ferry", "pw123456", "saf:k1", readOnly: false);

    [AvaloniaFact]
    public async Task Sharing_the_screen_needs_the_account_and_the_owner_s_consent_then_announces_and_stops()
    {
        using var platform = new FakePlatform();
        var transport = new FakeTransport();
        var app = Ui.Compose(platform, discoveryTransport: () => transport, hostPort: 0, screenPort: 0);

        // The fake head can't share a screen: a clear message, nothing runs.
        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(app.ScreenHost.IsRunning);
        Assert.Contains("can't share", app.SettingsPage.ScreenStatus);

        // Can share, but no account yet: the share account (user + password) comes first; no capture prompt is shown.
        platform.CanShareScreen = true;
        platform.ScreenSourceFactory = () => new FakeSource();
        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(app.ScreenHost.IsRunning);
        Assert.Contains("share account", app.SettingsPage.ScreenStatus);
        Assert.Equal(0, platform.ScreenCaptureRequests);

        // The owner declined the system "Start recording or casting" prompt.
        MakeAccount(platform, app);
        platform.ScreenSourceFactory = null;
        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(app.ScreenHost.IsRunning);
        Assert.Contains("recording or casting", app.SettingsPage.ScreenStatus);
        Assert.Equal(1, platform.ScreenCaptureRequests);

        // Consent accepted: the server is up, the status says so, the LAN hears screen=<port> with ftp=0.
        platform.ScreenSourceFactory = () => new FakeSource();
        var before = transport.Parsed().Count(m => m.IsResponse);
        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.True(app.ScreenHost.IsRunning);
        Assert.True(app.SettingsPage.ScreenSharing);
        Assert.Equal("Stop sharing screen", app.SettingsPage.ScreenButtonText);
        Assert.Contains("Sharing this phone's screen", app.SettingsPage.ScreenStatus);

        var id = Ferry.Screen.Auth.DeviceId.Of(platform.DeviceKey.PublicKey);
        var sent = transport.Parsed().Where(m => m.IsResponse).Skip(before).ToList();
        Assert.Contains(sent, m => m.Records.Any(r => r is TxtRecord t && t.Values.Contains("ftp=0")
                                                     && t.Values.Contains("screen=" + app.ScreenHost.Port)));
        Assert.Contains(sent, m => m.Records.Any(r => r is TxtRecord t && t.Values.Contains("id=" + id)));

        using (var tcp = new TcpClient())
        {
            await tcp.ConnectAsync(IPAddress.Loopback, app.ScreenHost.Port);
            Assert.True(tcp.Connected);
        }

        // Stop: off, button says Start again, and the announcement drops screen back to 0.
        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(app.ScreenHost.IsRunning);
        Assert.Equal("Start sharing screen", app.SettingsPage.ScreenButtonText);
        Assert.Contains(transport.Parsed().Where(m => m.IsResponse).Skip(before),
            m => m.Records.Any(r => r is TxtRecord t && t.Values.Contains("screen=0")));
    }

    [AvaloniaFact]
    public async Task Control_requires_accessibility_and_starts_off_until_toggled()
    {
        using var platform = new FakePlatform { CanShareScreen = true, ScreenSourceFactory = () => new FakeSource() };
        MakeAccount(platform);
        var app = Ui.Compose(platform, discoveryTransport: () => new FakeTransport(), hostPort: 0, screenPort: 0);

        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.True(app.ScreenHost.IsRunning);
        Assert.True(app.SettingsPage.ShowEnableControlHint);
        Assert.False(app.ScreenHost.CanAllowControl);
        Assert.False(app.ScreenHost.SetControl(true));

        app.SettingsPage.OpenAccessibilitySettingsCommand.Execute(null);
        Assert.Equal(1, platform.ControlSettingsRequests);

        platform.CanControlScreen = true;
        platform.FakeStorage.RaiseChanged();
        Assert.False(app.SettingsPage.ShowEnableControlHint);

        await app.SettingsPage.ToggleScreenCommand.ExecuteAsync(null);
        Assert.False(app.ScreenHost.IsRunning);
    }
}
