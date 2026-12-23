using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Core.Tests.TestUtil;
using Ferry.Screen.Auth;
using Ferry.Screen.Pairing;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Screen.Tests.Pairing;

public class PairingExchangeTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private sealed class Desk(string name) : IPairingDesk
    {
        public Func<PairingPeer, CancellationToken, Task<bool>> Answer = (_, _) => Task.FromResult(true);
        public bool FailSave;
        public readonly ConcurrentQueue<PairingPeer> Asked = new(), Withdrawn = new();
        public readonly ConcurrentQueue<(PairingPeer Peer, PairingGrant Grant)> Saved = new();
        public int Grants;

        public Task<bool> ApproveAsync(PairingPeer peer, CancellationToken ct) { Asked.Enqueue(peer); return Answer(peer, ct); }
        public Task<PairingGrant> GrantAsync(PairingPeer peer, CancellationToken ct)
        {
            Interlocked.Increment(ref Grants);
            return Task.FromResult(new PairingGrant(["192.168.1.2"], new FilesGrant(2121, name, "pw-" + name), new ScreenGrant(2122), "AA"));
        }
        public Task SaveAsync(PairingPeer peer, PairingGrant grant)
        {
            if (FailSave) throw new IOException("disk full");
            Saved.Enqueue((peer, grant));
            return Task.CompletedTask;
        }
        public Task WithdrawAsync(PairingPeer peer) { Withdrawn.Enqueue(peer); return Task.CompletedTask; }
        public void AssertNothingLeft()
        {
            Assert.Empty(Saved);
            Assert.Equal(Grants, Withdrawn.Count);
        }
    }

    private sealed class NoAdapters : IAdapterLookup { public AdapterInfo? AdapterFor(IPAddress local) => null; }

    private sealed class Rig : IAsyncDisposable
    {
        public readonly DeviceIdentity HostKey = NewKey(), JoinKey = NewKey();
        public readonly Desk HostDesk = new("host"), JoinDesk = new("join");
        public readonly X509Certificate2 Cert = NewCert();
        public readonly PairingHost Host;
        public readonly ConcurrentQueue<string> Numbers = new();
        public readonly ConcurrentQueue<PairingEnd> Attempts = new();
        public readonly TaskCompletionSource<PairingEnd> Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Rig(Action<PairingHostOptions>? configure = null, TimeProvider? time = null)
        {
            var o = new PairingHostOptions { Name = "Desk PC", BindAddress = IPAddress.Loopback, Port = 0, Addresses = [IPAddress.Loopback] };
            configure?.Invoke(o);
            Host = new PairingHost(o, Cert, HostKey, HostDesk, time);
            Host.NumberShown += (_, n) => Numbers.Enqueue(n);
            Host.AttemptEnded += (_, e) => Attempts.Enqueue(e);
            Host.Closed += e => Closed.TrySetResult(e);
        }

        public PairingJoiner Joiner(DeviceIdentity? key = null, Desk? desk = null) => new("Pixel", SiteKind.Phone, key ?? JoinKey, desk ?? JoinDesk);
        public Task<PairingPeer> ScanAsync(PairingInvite? invite = null, Desk? desk = null) =>
            Joiner(desk: desk).JoinByInviteAsync(invite ?? Host.Invite!, CancellationToken.None).WaitAsync(Limit);
        public async Task<string?> ReadNumberAsync()
        {
            await Until(() => !Numbers.IsEmpty);
            return Numbers.Last();
        }
        public Task<PairingPeer> TypeAsync(Func<Task<string?>>? type = null) =>
            Joiner().JoinByNumberAsync(IPAddress.Loopback, Host.Port, (_, _) => (type ?? ReadNumberAsync)(), CancellationToken.None).WaitAsync(Limit);
        public ValueTask DisposeAsync() => new(Host.StopAsync());
    }

    private static DeviceIdentity NewKey() => DeviceIdentity.LoadOrCreate(new InMemorySecretStore());

    private static X509Certificate2 NewCert()
    {
        using var rsa = RSA.Create(2048);
        using var c = new CertificateRequest("CN=Ferry", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private static async Task Until(Func<bool> done)
    {
        var end = DateTime.UtcNow + Limit;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "timed out");
            await Task.Delay(10);
        }
    }

    private static async Task<PairingEnd> Fails(Task pairing) => (await Assert.ThrowsAsync<PairingException>(() => pairing)).Reason;

    [Fact]
    public async Task A_scan_pairs_both_ways_and_closes_the_port()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var port = r.Host.Port;
        var host = await r.ScanAsync();

        Assert.Equal(("Desk PC", r.HostKey.Id), (host.Name, host.DeviceId));
        var asked = Assert.Single(r.HostDesk.Asked);
        Assert.Equal(("Pixel", SiteKind.Phone, r.JoinKey.Id), (asked.Name, asked.Kind, asked.DeviceId));
        Assert.Equal("join", Assert.Single(r.HostDesk.Saved).Grant.Files!.User);
        var got = Assert.Single(r.JoinDesk.Saved).Grant;
        Assert.Equal("host", got.Files!.User);
        Assert.Equal(CertificateProvider.Fingerprint(r.Cert), got.Fingerprint); // the certificate seen, not the one claimed
        Assert.Empty(r.Numbers);
        Assert.Equal(PairingEnd.Paired, await r.Closed.Task.WaitAsync(Limit));
        Assert.Null(r.Host.Invite);
        await Assert.ThrowsAnyAsync<SocketException>(async () => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, port); });
    }

    [Fact]
    public async Task A_typed_number_pairs()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        await r.TypeAsync();
        Assert.Matches("^[0-9]{6}$", Assert.Single(r.Numbers));
        Assert.Single(r.HostDesk.Saved);
        Assert.Single(r.JoinDesk.Saved);
    }

    [Fact]
    public async Task A_mistyped_number_may_be_typed_again()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var tries = 0;
        await r.TypeAsync(async () => { var n = await r.ReadNumberAsync(); return ++tries < 3 ? "x" + n : n![..3] + " " + n[3..]; });
        Assert.Single(r.JoinDesk.Saved);
    }

    [Fact]
    public async Task A_wrong_number_saves_nothing_and_never_asks_the_host()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.WrongCode, await Fails(r.TypeAsync(() => Task.FromResult<string?>("nope"))));
        await Until(() => r.Attempts.Contains(PairingEnd.WrongCode));
        Assert.Empty(r.HostDesk.Asked);
        r.HostDesk.AssertNothingLeft();
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task Backing_out_of_the_number_saves_nothing()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.Cancelled, await Fails(r.TypeAsync(() => Task.FromResult<string?>(null))));
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task An_impostor_in_the_middle_makes_the_numbers_differ()
    {
        await using var real = new Rig();
        await using var impostor = new Rig();
        await real.Host.StartAsync();
        await impostor.Host.StartAsync();
        // The impostor joins the real PC while the victim joins the impostor; the victim types what the real PC shows.
        var hold = new TaskCompletionSource<string?>();
        var relay = new PairingJoiner("Pixel", SiteKind.Phone, NewKey(), new Desk("evil"))
            .JoinByNumberAsync(IPAddress.Loopback, real.Host.Port, (_, _) => hold.Task, CancellationToken.None);
        Assert.Equal(PairingEnd.WrongCode, await Fails(impostor.TypeAsync(real.ReadNumberAsync)));
        impostor.JoinDesk.AssertNothingLeft();
        hold.SetResult(null);
        await Fails(relay);
        real.HostDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task Another_certificate_never_gets_the_token()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var other = r.Host.Invite! with { Fingerprint = CertificateProvider.FormatFingerprint(new byte[32]) };
        Assert.Equal(PairingEnd.NoAnswer, await Fails(r.ScanAsync(other)));
        await Task.Delay(100);
        Assert.Empty(r.Attempts); // not even a hello arrived
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task Three_wrong_tokens_close_the_port()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var wrong = r.Host.Invite! with { Token = new byte[16] };
        for (var i = 0; i < 3; i++) Assert.Equal(PairingEnd.WrongCode, await Fails(r.ScanAsync(wrong)));
        Assert.Equal(PairingEnd.WrongCode, await r.Closed.Task.WaitAsync(Limit));
        Assert.Empty(r.HostDesk.Asked);
        r.HostDesk.AssertNothingLeft();
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task Deny_leaves_nothing_and_says_so()
    {
        await using var r = new Rig();
        r.HostDesk.Answer = (_, _) => Task.FromResult(false);
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.Denied, await Fails(r.ScanAsync()));
        r.HostDesk.AssertNothingLeft();
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task No_answer_at_the_host_counts_as_no()
    {
        await using var r = new Rig(o => o.ApprovalTimeout = TimeSpan.FromMilliseconds(200));
        r.HostDesk.Answer = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return true; };
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.Denied, await Fails(r.ScanAsync()));
        r.HostDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task The_joiner_saying_no_tells_the_host_nothing_is_paired()
    {
        await using var r = new Rig();
        r.JoinDesk.Answer = (_, _) => Task.FromResult(false);
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.Cancelled, await Fails(r.ScanAsync()));
        await Until(() => r.Attempts.Contains(PairingEnd.Cancelled));
        Assert.Empty(r.HostDesk.Asked);
    }

    [Fact]
    public async Task A_host_that_cannot_save_takes_everything_back()
    {
        await using var r = new Rig();
        r.HostDesk.FailSave = true;
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.Failed, await Fails(r.ScanAsync()));
        await Until(() => r.HostDesk.Withdrawn.Count == 1);
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task Closing_the_panel_midway_takes_everything_back()
    {
        await using var r = new Rig();
        var asked = new TaskCompletionSource();
        r.HostDesk.Answer = async (_, ct) => { asked.SetResult(); await Task.Delay(Timeout.Infinite, ct); return true; };
        await r.Host.StartAsync();
        var scan = r.ScanAsync();
        await asked.Task.WaitAsync(Limit);
        await r.Host.StopAsync();
        Assert.Equal(PairingEnd.Cancelled, await Fails(scan));
        r.HostDesk.AssertNothingLeft();
        r.JoinDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task The_panel_expires_after_five_minutes()
    {
        var time = new FakeTimeProvider();
        await using var r = new Rig(time: time);
        await r.Host.StartAsync();
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromMinutes(5), r.Host.ExpiresAt);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(PairingEnd.Expired, await r.Closed.Task.WaitAsync(Limit));
        Assert.Null(r.Host.Invite);
        Assert.Equal(0, r.Host.Port);
    }

    [Fact]
    public async Task Silent_connections_do_not_block_a_real_one()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        using var silent = new TcpClient();
        await silent.ConnectAsync(IPAddress.Loopback, r.Host.Port);
        await r.ScanAsync();
        Assert.Single(r.JoinDesk.Saved);
    }

    [Fact]
    public async Task A_second_device_meanwhile_is_told_busy_and_the_owner_can_drop_the_first()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var hold = new TaskCompletionSource<string?>();
        var first = r.TypeAsync(() => hold.Task);
        await Until(() => !r.Numbers.IsEmpty);
        var second = new Desk("second");
        Assert.Equal(PairingEnd.Busy, await Fails(r.Joiner(NewKey(), second).JoinByInviteAsync(r.Host.Invite!, CancellationToken.None).WaitAsync(Limit)));
        r.Host.DropCurrent();
        await Until(() => !r.Attempts.IsEmpty);
        await r.Joiner(NewKey(), second).JoinByInviteAsync(r.Host.Invite!, CancellationToken.None).WaitAsync(Limit);
        Assert.Single(second.Saved);
        hold.SetResult("000000");
        await Assert.ThrowsAsync<PairingException>(() => first);
    }

    [Fact]
    public async Task Many_early_leavers_do_not_use_up_the_places()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        for (var i = 0; i < 30; i++)
        {
            using var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, r.Host.Port);
        }
        await Task.Delay(200);
        await r.ScanAsync();
        Assert.Single(r.JoinDesk.Saved);
    }

    [Fact]
    public async Task An_untrusted_network_gets_no_answer()
    {
        await using var r = new Rig(o => o.Trust = new NetworkTrust(new NoAdapters()) { TreatLoopbackAsLocal = false });
        await r.Host.StartAsync();
        Assert.Equal(PairingEnd.NoAnswer, await Fails(r.ScanAsync()));
        Assert.Empty(r.Attempts);
    }

    [Fact]
    public async Task A_device_cannot_pair_with_itself()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        await Fails(r.Joiner(r.HostKey).JoinByInviteAsync(r.Host.Invite!, CancellationToken.None).WaitAsync(Limit));
        r.HostDesk.AssertNothingLeft();
    }

    [Fact]
    public async Task A_dead_address_in_the_code_does_not_matter()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        var invite = r.Host.Invite! with { Addresses = [IPAddress.Parse("127.0.0.9"), IPAddress.Loopback] };
        await r.ScanAsync(invite);
        Assert.Single(r.JoinDesk.Saved);
    }

    [Fact]
    public async Task A_taken_port_falls_back_to_a_free_one()
    {
        var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        try
        {
            var port = ((IPEndPoint)taken.LocalEndpoint).Port;
            await using var r = new Rig(o => o.Port = port);
            await r.Host.StartAsync();
            Assert.NotEqual(port, r.Host.Port);
            Assert.Equal(r.Host.Port, r.Host.Invite!.Port);
            await r.ScanAsync();
        }
        finally { taken.Stop(); }
    }

    [Fact]
    public async Task Someone_else_proving_a_key_they_do_not_hold_is_refused()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, r.Host.Port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("ferry");
        var nonce = new byte[32];
        await PairingCodec.WriteAsync(ssl, new PairHello(1, "Pixel", SiteKind.Phone, r.JoinKey.PublicKey, PairingCrypto.Commit(r.JoinKey.PublicKey, nonce)), CancellationToken.None);
        await PairingCodec.ReadAsync<PairChallenge>(ssl, CancellationToken.None);
        await PairingCodec.WriteAsync(ssl, new PairProof(nonce, new byte[64], r.Host.Invite!.Token), CancellationToken.None);
        Assert.Equal(PairingEnd.Failed, await Fails(PairingCodec.ReadAsync<PairHostProof>(ssl, CancellationToken.None)));
        Assert.Empty(r.HostDesk.Asked);
    }

    [Fact]
    public async Task Another_version_is_named_as_such()
    {
        await using var r = new Rig();
        await r.Host.StartAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, r.Host.Port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("ferry");
        await PairingCodec.WriteAsync(ssl, new PairHello(2, "Pixel", SiteKind.Phone, r.JoinKey.PublicKey, new byte[32]), CancellationToken.None);
        Assert.Equal(PairingEnd.OtherVersion, await Fails(PairingCodec.ReadAsync<PairChallenge>(ssl, CancellationToken.None)));
    }
}
