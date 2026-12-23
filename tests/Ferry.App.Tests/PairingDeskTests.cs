using System.Net;
using Ferry.App.Services;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;

namespace Ferry.App.Tests;

public sealed class PairingDeskTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Fingerprint = CertificateProvider.FormatFingerprint(new byte[32]);

    private readonly TempDir _dir = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly UserStore _users;
    private readonly AllowedDevices _allowed;
    private readonly SiteStore _sites;
    private readonly PairedDevices _paired;
    private readonly string _folder;
    private PairingOffer _offer;

    public PairingDeskTests()
    {
        _users = new UserStore(_dir.Combine("users.json"));
        _allowed = new AllowedDevices(_dir.Combine("screen-devices.json"));
        _sites = new SiteStore(_dir.Combine("sites.json"), _secrets);
        _paired = new PairedDevices(_dir.Combine("paired.json"), _users, _allowed);
        _folder = Directory.CreateDirectory(_dir.Combine("share")).FullName;
        _offer = new PairingOffer(_folder, 2121, 2122);
    }

    public void Dispose() => _dir.Dispose();

    private PairingDesk Desk() => new(_users, _allowed, _paired, _sites, () => _offer, (_, _) => Task.FromResult(true),
        () => [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("100.64.0.7")], () => Fingerprint);

    private static PairingPeer Peer(string name = "Pixel", byte key = 1, string address = "192.168.1.30")
    {
        byte[] spki = [.. Enumerable.Repeat(key, 91)];
        return new PairingPeer(DeviceId.Of(spki), name, SiteKind.Phone, spki, IPAddress.Parse(address));
    }

    private static PairingGrant Theirs(FilesGrant? files = null, ScreenGrant? screen = null, params string[] addresses) =>
        new(addresses.Length == 0 ? ["100.64.0.9", "192.168.1.30"] : addresses, files ?? new FilesGrant(2121, "desk-abc", "secret"), screen, Fingerprint);

    [Fact]
    public async Task Gives_an_account_for_that_device_alone_and_its_screen_key()
    {
        var grant = await Desk().GrantAsync(Peer("My Pixel 9"), Ct);
        var user = Assert.Single(_users.Users);
        Assert.Equal($"My-Pixel-9-{Peer().DeviceId[..8].ToLowerInvariant()}", user.Name);
        Assert.Equal((_folder, false, Peer().DeviceId), (user.RootPath, user.ReadOnly, user.DeviceId));
        Assert.Equal((2121, user.Name), (grant.Files!.Port, grant.Files.User));
        Assert.True(grant.Files.Password.Length >= 43); // 32 random bytes
        Assert.NotNull(_users.Authenticate(user.Name, grant.Files.Password));
        Assert.Equal(2122, grant.Screen!.Port);
        Assert.NotNull(_allowed.Find(Peer().PublicKey));
        Assert.Equal(["192.168.1.20", "100.64.0.7"], grant.Addresses);
        Assert.DoesNotContain(grant.Files.Password, File.ReadAllText(_dir.Combine("users.json")) + grant + grant.Files);
    }

    [Fact]
    public async Task Only_what_is_ticked_is_given()
    {
        _offer = new PairingOffer(null, 2121, null);
        var grant = await Desk().GrantAsync(Peer(), Ct);
        Assert.Null(grant.Files);
        Assert.Null(grant.Screen);
        Assert.Empty(_users.Users);
        Assert.Empty(_allowed.Devices);
    }

    [Fact]
    public async Task Keeps_what_it_was_given_as_a_site()
    {
        await Desk().SaveAsync(Peer(), Theirs(screen: new ScreenGrant(2200)));
        var site = Assert.Single(_sites.Sites);
        Assert.Equal(("Pixel", SiteKind.Phone, Peer().DeviceId), (site.Name, site.Kind, site.DeviceId));
        var p = _sites.Resolve(site);
        Assert.Equal(("192.168.1.30", 2121, Protocol.FtpsExplicit, "desk-abc", "secret", Fingerprint),
            (p.Host, p.Port, p.Protocol, p.User, p.Password, p.PinnedFingerprint));
        Assert.Equal(["100.64.0.9"], site.OtherHosts!);
        Assert.Equal((2200, Fingerprint), (site.ScreenPort, site.ScreenFingerprint));
        Assert.DoesNotContain("secret", File.ReadAllText(_dir.Combine("sites.json")));
    }

    [Fact]
    public async Task Bad_addresses_fall_back_to_the_one_that_answered()
    {
        await Desk().SaveAsync(Peer(address: "100.64.0.3"), Theirs(addresses: ["8.8.8.8", "127.0.0.1", "x", "example.com"]));
        var site = Assert.Single(_sites.Sites);
        Assert.Equal("100.64.0.3", site.ProfileWithoutSecret.Host);
        Assert.Empty(site.OtherHosts ?? []);
    }

    [Fact]
    public async Task Nothing_given_makes_no_site()
    {
        await Desk().SaveAsync(Peer(), new PairingGrant(["192.168.1.30"], null, null, Fingerprint));
        await Desk().SaveAsync(Peer(), new PairingGrant(["192.168.1.30"], new FilesGrant(0, "x", "y"), null, Fingerprint));
        await Desk().SaveAsync(Peer(), Theirs() with { Fingerprint = "nonsense" });
        Assert.Empty(_sites.Sites);
    }

    [Fact]
    public async Task Pairing_again_replaces_and_ends_the_old_sessions()
    {
        var ended = new List<string>();
        var desk = Desk();
        var first = await desk.GrantAsync(Peer(), Ct);
        await desk.SaveAsync(Peer(), Theirs());
        var id = _sites.Sites[0].Id;
        _sites.Save("Phone in the kitchen", _sites.Resolve(_sites.Sites[0]), "Home", id);
        _users.AccountChanged += ended.Add;

        var again = Desk();
        var second = await again.GrantAsync(Peer("Renamed"), Ct);
        await again.SaveAsync(Peer("Renamed"), Theirs(new FilesGrant(2121, "new", "newer")));

        Assert.Contains(first.Files!.User, ended);
        Assert.Null(_users.Authenticate(first.Files.User, first.Files.Password));
        Assert.Equal(second.Files!.User, Assert.Single(_users.Users).Name);
        Assert.Single(_allowed.Devices);
        Assert.Single(_paired.Devices);
        var site = Assert.Single(_sites.Sites);
        Assert.Equal((id, "Phone in the kitchen", "Home"), (site.Id, site.Name, site.Folder)); // the owner's own name stays
        Assert.Equal("newer", _sites.Resolve(site).Password);
    }

    [Fact]
    public async Task Same_name_is_not_the_same_device()
    {
        foreach (byte key in new byte[] { 1, 2 })
        {
            var desk = Desk();
            await desk.GrantAsync(Peer(key: key), Ct);
            await desk.SaveAsync(Peer(key: key), Theirs());
        }
        Assert.Equal(2, _users.Users.Count);
        Assert.Equal(2, _sites.Sites.Count);
        Assert.Equal(2, _paired.Devices.Count);
        _paired.Remove(Peer(key: 1).DeviceId);
        Assert.Equal(Peer(key: 2).DeviceId, Assert.Single(_users.Users).DeviceId);
        Assert.NotNull(_allowed.Find(Peer(key: 2).PublicKey));
    }

    [Fact]
    public async Task A_failed_first_pairing_leaves_nothing()
    {
        var desk = Desk();
        await desk.GrantAsync(Peer(), Ct);
        await desk.SaveAsync(Peer(), Theirs());
        var secrets = _sites.Sites[0].Id;
        await desk.WithdrawAsync(Peer());
        Assert.Empty(_users.Users);
        Assert.Empty(_allowed.Devices);
        Assert.Empty(_paired.Devices);
        Assert.Empty(_sites.Sites);
        Assert.Null(_secrets.Get($"site:{secrets}"));
    }

    [Fact]
    public async Task A_failed_second_pairing_brings_the_first_back()
    {
        var desk = Desk();
        var first = await desk.GrantAsync(Peer(), Ct);
        await desk.SaveAsync(Peer(), Theirs());

        _offer = new PairingOffer(null, 2121, null);
        var again = Desk();
        await again.GrantAsync(Peer(), Ct);
        Assert.Empty(_users.Users);
        await again.SaveAsync(Peer(), Theirs(new FilesGrant(2121, "new", "newer")));
        await again.WithdrawAsync(Peer());

        Assert.NotNull(_users.Authenticate(first.Files!.User, first.Files.Password));
        Assert.NotNull(_allowed.Find(Peer().PublicKey));
        Assert.Equal("secret", _sites.Resolve(Assert.Single(_sites.Sites)).Password);
        Assert.Single(_paired.Devices);
    }

    [Fact]
    public async Task A_folder_that_must_not_be_shared_is_refused_and_leaves_nothing()
    {
        _offer = new PairingOffer(Environment.GetFolderPath(Environment.SpecialFolder.Windows), 2121, 2122);
        var desk = Desk();
        await Assert.ThrowsAsync<ArgumentException>(() => desk.GrantAsync(Peer(), Ct));
        await desk.WithdrawAsync(Peer());
        Assert.Empty(_users.Users);
        Assert.Empty(_allowed.Devices);
        Assert.Empty(_paired.Devices);
    }

    [Fact]
    public async Task Remove_takes_back_the_access_even_after_the_account_was_renamed()
    {
        var desk = Desk();
        await desk.GrantAsync(Peer(), Ct);
        await desk.SaveAsync(Peer(), Theirs());
        _users.AddOrUpdate("ali", "rahsia123", _folder, false);
        _users.Rename(_users.Users.First(u => u.DeviceId != null).Name, "phone", "another-password", _folder, false);
        var revoked = 0;
        var ended = new List<string>();
        _allowed.Revoked += _ => revoked++;
        _users.AccountChanged += ended.Add;

        _paired.Remove(Peer().DeviceId);

        Assert.Equal("ali", Assert.Single(_users.Users).Name);
        Assert.Equal((1, "phone"), (revoked, Assert.Single(ended)));
        Assert.Empty(_paired.Devices);
        Assert.Single(_sites.Sites); // what the other device gave us is ours to delete
    }

    [Fact]
    public async Task The_list_says_what_each_device_may_do_and_survives_a_restart()
    {
        await Desk().GrantAsync(Peer(), Ct);
        _allowed.Revoke(_allowed.Devices[0].Id);
        var back = new PairedDevices(_dir.Combine("paired.json"), new UserStore(_dir.Combine("users.json")), _allowed);
        var d = Assert.Single(back.Devices);
        Assert.Equal(("Pixel", SiteKind.Phone, true, false), (d.Name, d.Kind, back.HasFiles(d.DeviceId), back.HasScreen(d.DeviceId)));
    }

    [Fact]
    public void A_damaged_list_is_not_a_crash()
    {
        File.WriteAllText(_dir.Combine("paired.json"), "{oops");
        Assert.Empty(new PairedDevices(_dir.Combine("paired.json"), _users, _allowed).Devices);
    }

    [Fact]
    public async Task Pointing_a_paired_site_elsewhere_by_hand_forgets_its_other_addresses()
    {
        await Desk().SaveAsync(Peer(), Theirs());
        var site = _sites.Sites[0];
        _sites.Save(site.Name, _sites.Resolve(site) with { User = "x" }, id: site.Id);
        Assert.Equal((Peer().DeviceId, 1), (_sites.Sites[0].DeviceId, _sites.Sites[0].OtherHosts!.Count));
        _sites.Save(site.Name, _sites.Resolve(site) with { Host = "10.0.0.5" }, id: site.Id);
        Assert.Null(_sites.Sites[0].DeviceId);
        Assert.Null(_sites.Sites[0].OtherHosts);
    }
}
