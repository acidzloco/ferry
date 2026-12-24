using System.Net;
using Avalonia.Headless.XUnit;
using Ferry.Core.Discovery;
using Ferry.Mobile.Services;
using Ferry.Mobile.Tests.TestUtil;
using Ferry.Mobile.ViewModels;
using Ferry.Mobile.Views;

namespace Ferry.Mobile.Tests;

public class DiscoveryTests
{
    private sealed class FakeTransport : IMdnsTransport
    {
        public readonly List<byte[]> Sent = [];
        public event Action<ReceivedPacket>? Received;

        public void Send(byte[] packet, IPEndPoint? to = null)
        {
            lock (Sent) Sent.Add(packet);
        }

        public void Feed(byte[] packet) => Received?.Invoke(new ReceivedPacket(packet));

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
    }

    private static byte[] Announcement(string label)
    {
        var ad = new MdnsAdvertisement(label, label.ToLowerInvariant(), [IPAddress.Parse("192.168.5.20")], 2121, 2122,
            "OTHERDEVICEID0000000000000000000000000000000000", label);
        var m = new MdnsMessage { IsResponse = true, Authoritative = true };
        m.Records.AddRange(ad.Records());
        return m.ToBytes();
    }

    [AvaloniaFact]
    public async Task The_phone_asks_the_lan_and_shows_a_found_host_through_the_site_editor()
    {
        using var platform = new FakePlatform();
        var transport = new FakeTransport();
        var app = Ui.Compose(platform, discoveryTransport: () => transport);

        // As it starts, the phone asks the LAN for Ferry hosts (PTR query).
        Assert.Contains(transport.Parsed(), m => !m.IsResponse && m.Questions.Any(q => q.Name == FerryService.Type));
        Assert.False(app.SitesPage.HasFound);

        transport.Feed(Announcement("GamingPC"));

        Assert.True(app.SitesPage.HasFound);
        var row = Assert.Single(app.SitesPage.Found);
        Assert.Equal("GamingPC", row.Name);
        Assert.Equal("192.168.5.20:2121", row.Address);

        app.SitesPage.AddFoundCommand.Execute(row);
        var sheet = Assert.IsType<SiteEditorSheet>(app.Dialogs.Top);
        Assert.Equal("Add site", sheet.Title);
        Assert.Equal("GamingPC", sheet.Editor.Name);
        Assert.Equal("192.168.5.20", sheet.Editor.Host);
        Assert.Equal(2121, sheet.Editor.Port);
        Assert.Equal(2122, sheet.Editor.ScreenPort);
        Assert.Empty(app.Sites.Sites); // nothing is saved until Save

        sheet.SaveCommand.Execute(null);
        await Task.Yield();
        var site = Assert.Single(app.Sites.Sites);
        Assert.Equal("GamingPC", site.Name);
        Assert.Equal("192.168.5.20", site.ProfileWithoutSecret.Host);
        Assert.Equal(2121, site.ProfileWithoutSecret.Port);
    }

    [AvaloniaFact]
    public void Cancelling_the_editor_leaves_no_site_behind()
    {
        using var platform = new FakePlatform();
        var transport = new FakeTransport();
        var app = Ui.Compose(platform, discoveryTransport: () => transport);
        transport.Feed(Announcement("GamingPC"));

        app.SitesPage.AddFoundCommand.Execute(app.SitesPage.Found.Single());
        Assert.IsType<SiteEditorSheet>(app.Dialogs.Top);
        app.Dialogs.CancelTop();

        Assert.Empty(app.Sites.Sites);
        Assert.Single(app.SitesPage.Found); // the hint is still there to add later
    }

    [Fact]
    public void The_phone_announces_presence_with_zero_ports_until_it_hosts()
    {
        using var platform = new FakePlatform();
        var transport = new FakeTransport();
        _ = Ui.Compose(platform, discoveryTransport: () => transport);

        var sent = transport.Parsed();
        Assert.Contains(sent, m => m.IsResponse && m.Records.OfType<SrvRecord>().Any(s => s.Port == 0));
    }
}
