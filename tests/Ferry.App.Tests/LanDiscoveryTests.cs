using System.Net;
using Ferry.App.Services;
using Ferry.App.Tests.Fakes;
using Ferry.App.ViewModels;
using Ferry.Core.Discovery;
using Ferry.Core.Sites;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.App.Tests;

public class LanDiscoveryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.5.20");
    private const string VectorId = "LTJFF6YM5CJSINX27DGNCBAJQG4J5ZFNNOP6TYVCW7TRVLFSPTJQ";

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

    private static MdnsAdvertisement Other(string label = "Laptop", string id = "OTHERDEVICEID0000000000000000000000000000000000") =>
        new(label, label.ToLowerInvariant(), [Lan], 2121, 2122, id, label);

    [Fact]
    public void The_advertisement_carries_machine_name_lan_address_ports_and_device_id()
    {
        var ad = LanDiscovery.Advertisement("Deskop-LSB2P2G", [Lan], 2121, 2122, VectorId);

        Assert.Equal("Deskop-LSB2P2G", ad.InstanceLabel);
        Assert.Equal("deskop-lsb2p2g", ad.HostLabel);
        Assert.Equal("deskop-lsb2p2g.local", ad.HostName);
        Assert.Equal("Deskop-LSB2P2G._ferry._tcp.local", ad.InstanceName);
        Assert.Equal(2121, ad.FtpPort);
        Assert.Equal(2122, ad.ScreenPort);
        var txt = Assert.IsType<TxtRecord>(ad.Records().Single(r => r.Type == DnsType.Txt));
        Assert.Contains("id=" + VectorId, txt.Values);
        Assert.Contains("name=Deskop-LSB2P2G", txt.Values);

        // Screen off -> screen=0 in the TXT.
        var off = LanDiscovery.Advertisement("PC", [], 2121, 0, VectorId);
        Assert.Contains("screen=0", ((TxtRecord)off.Records().Single(r => r.Type == DnsType.Txt)).Values);
    }

    [Fact]
    public void Start_announces_this_host_and_lists_another_one_but_not_itself()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var discovery = new LanDiscovery(LanDiscovery.Advertisement("Deskop", [Lan], 2121, 2122, VectorId), time, () => transport);
        var changed = 0;
        discovery.Changed += () => changed++;

        discovery.Start();
        var sent = transport.Parsed();
        Assert.Contains(sent, m => m.IsResponse && m.Records.Any(r => r is TxtRecord t && t.Values.Contains("id=" + VectorId)));
        Assert.Contains(sent, m => !m.IsResponse && m.Questions.Any(q => q.Name == FerryService.Type));

        // Another host's announcement shows up; our own does not.
        transport.Feed(Announcement(Other()));
        transport.Feed(Announcement(LanDiscovery.Advertisement("Deskop", [Lan], 2121, 2122, VectorId)));

        var host = Assert.Single(discovery.Hosts);
        Assert.Equal("Laptop", host.Name);
        Assert.Equal("Laptop._ferry._tcp.local", host.InstanceName);
        Assert.Equal(Lan.ToString(), host.Addresses[0].ToString());
        Assert.True(changed > 0);

        discovery.Dispose();
        Assert.Empty(discovery.Hosts);
    }

    private static byte[] Announcement(MdnsAdvertisement ad)
    {
        var m = new MdnsMessage { IsResponse = true, Authoritative = true };
        m.Records.AddRange(ad.Records());
        return m.ToBytes();
    }

    [Fact]
    public async Task A_found_host_fills_the_site_editor_and_saves_only_when_confirmed()
    {
        var time = new FakeTimeProvider(Start);
        using var transport = new FakeTransport();
        using var discovery = new LanDiscovery(LanDiscovery.Advertisement("Deskop", [Lan], 2121, 2122, VectorId), time, () => transport);
        using var dir = new TempDir();
        var store = new SiteStore(dir.Combine("sites.json"), new InMemorySecretStore());
        var dialogs = new FakeDialogs();
        var vm = new SitesViewModel(store, dialogs, discovery: discovery);
        discovery.Start();
        transport.Feed(Announcement(Other()));

        var row = Assert.Single(vm.Found);
        Assert.True(vm.HasFound);
        Assert.Equal("Laptop", row.Name);
        Assert.Equal("192.168.5.20:2121", row.Address);

        // The owner cancels the editor: nothing is saved.
        dialogs.SiteEditor = _ => false;
        await vm.AddFoundCommand.ExecuteAsync(row);
        Assert.Empty(store.Sites);
        var editor = dialogs.LastEditor!;
        Assert.Equal("Laptop", editor.Name);
        Assert.Equal("192.168.5.20", editor.Host);
        Assert.Equal(2121, editor.Port);
        Assert.Equal(2122, editor.ScreenPort);
        Assert.Equal(SiteKind.PC, editor.Kind);

        // Confirmed (with a password): the site is saved like any other.
        dialogs.SiteEditor = e => { e.Password = "pw"; return true; };
        await vm.AddFoundCommand.ExecuteAsync(row);
        var site = Assert.Single(store.Sites);
        Assert.Equal("Laptop", site.Name);
        Assert.Equal("192.168.5.20", site.ProfileWithoutSecret.Host);
        Assert.Equal("pw", store.Resolve(site).Password);
        Assert.Null(site.ProfileWithoutSecret.PinnedFingerprint); // pinned on first connect, not from discovery

        // A host with no screen announced keeps the default screen port in the editor.
        dialogs.SiteEditor = _ => false;
        transport.Feed(Announcement(new MdnsAdvertisement("Box", "box", [Lan], 2121, 0, "BOXDEVICEID00000000000000000000000000000000000", "Box")));
        await vm.AddFoundCommand.ExecuteAsync(vm.Found.Single(f => f.Name == "Box"));
        Assert.Equal(Site.DefaultScreenPort, dialogs.LastEditor!.ScreenPort);
    }

    [Fact]
    public async Task AppServices_creates_discovery_with_a_fake_transport_and_starts_it_on_launch()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider(Start);
        var transport = new FakeTransport();
        var services = AppServices.Create(new AppPaths(dir.Combine("Ferry")), new InMemorySecretStore(), new RecordingDispatcher(), new ManualTicker(),
            new FakeDialogs(), _ => { }, time: time, discoveryTransport: () => transport);

        Assert.NotNull(services.Discovery);
        await services.StartAsync();
        var sent = transport.Parsed();
        Assert.Contains(sent, m => m.IsResponse && m.Records.Any(r => r is PtrRecord p && p.Name == FerryService.Type));
        await services.ShutdownAsync(TimeSpan.FromSeconds(5));
    }
}
