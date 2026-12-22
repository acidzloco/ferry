using System.Net;
using System.Security.Cryptography;
using FluentFTP;
using FluentFTP.Exceptions;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class FtpServerTests
{
    internal static AsyncFtpClient Client(TestServer s, bool tls = false, string user = TestServer.User, string pass = TestServer.Pass)
    {
        var c = new AsyncFtpClient("127.0.0.1", user, pass, s.Port);
        c.Config.EncryptionMode = tls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None;
        c.Config.ValidateAnyCertificate = true;
        c.Config.ConnectTimeout = 10000;
        c.Config.ReadTimeout = 10000;
        c.Config.DataConnectionConnectTimeout = 10000;
        return c;
    }

    [Fact]
    public async Task Login_and_list_root()
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllBytes(s.Root.Combine("a.txt"), new byte[321]);
        await using var c = Client(s);
        await c.Connect();
        var list = await c.GetListing("/");
        var a = Assert.Single(list, i => i.Name == "a.txt");
        Assert.Equal(321, a.Size);
    }

    [Fact]
    public async Task Upload_download_roundtrip_binary()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024);
        await using var c = Client(s);
        await c.Connect();
        Assert.Equal(FtpStatus.Success, await c.UploadBytes(data, "/up.bin"));
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(File.ReadAllBytes(s.Root.Combine("up.bin"))));
        var back = await c.DownloadBytes("/up.bin", CancellationToken.None);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(back));
    }

    [Fact]
    public async Task Wrong_password_rejected()
    {
        await using var s = await TestServer.StartAsync();
        await using var c = Client(s, pass: "salah");
        await Assert.ThrowsAsync<FtpAuthenticationException>(() => c.Connect());
    }

    [Fact]
    public async Task Five_bad_logins_then_blocked()
    {
        await using var s = await TestServer.StartAsync();
        for (var i = 0; i < 5; i++)
        {
            var (raw, greet) = await RawFtp.ConnectAsync(s.Port);
            using (raw)
            {
                Assert.StartsWith("220", greet);
                await raw.SendAsync("USER ali");
                try { Assert.StartsWith("530", await raw.SendAsync("PASS salah")); }
                catch (IOException) { } // fifth failure may close right after replying 421
            }
        }
        var (blocked, greeting) = await RawFtp.ConnectAsync(s.Port);
        using (blocked) Assert.StartsWith("421", greeting);
    }

    [Fact]
    public async Task ReadOnly_user_cannot_upload()
    {
        await using var s = await TestServer.StartAsync(readOnly: true);
        await using var c = Client(s);
        await c.Connect();
        try
        {
            var status = await c.UploadBytes([1, 2, 3], "/no.bin");
            Assert.NotEqual(FtpStatus.Success, status);
        }
        catch (FtpException) { }
        Assert.False(File.Exists(s.Root.Combine("no.bin")));
    }

    [Fact]
    public async Task Escape_via_protocol_rejected()
    {
        await using var s = await TestServer.StartAsync();
        var outside = Path.Combine(Path.GetDirectoryName(s.Root.Path)!, "outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        try
        {
            var (raw, _) = await RawFtp.ConnectAsync(s.Port);
            using var _r = raw;
            Assert.StartsWith("230", await raw.LoginAsync());
            await raw.SendAsync("TYPE I");
            Assert.StartsWith("550", await raw.SendAsync("RETR ../" + Path.GetFileName(outside)));
            Assert.StartsWith("550", await raw.SendAsync("CWD .."));
            Assert.StartsWith("550", await raw.SendAsync("SIZE " + outside));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task Resume_upload_with_rest()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        File.WriteAllBytes(s.Root.Combine("big.bin"), data[..(1024 * 1024)]);
        var local = s.Data.Combine("big.bin");
        File.WriteAllBytes(local, data);
        await using var c = Client(s);
        await c.Connect();
        Assert.Equal(FtpStatus.Success, await c.UploadFile(local, "/big.bin", FtpRemoteExists.Resume));
        Assert.Equal(data, File.ReadAllBytes(s.Root.Combine("big.bin")));
    }

    [Fact]
    public async Task Rest_then_retr_reads_from_offset()
    {
        await using var s = await TestServer.StartAsync();
        var data = RandomNumberGenerator.GetBytes(10000);
        File.WriteAllBytes(s.Root.Combine("r.bin"), data);
        await using var c = Client(s);
        await c.Connect();
        await using var stream = await c.OpenRead("/r.bin", FtpDataType.Binary, 1000, true);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        Assert.Equal(data[1000..], ms.ToArray());
    }

    [Fact]
    public async Task Ftps_explicit_works()
    {
        await using var s = await TestServer.StartAsync();
        await using var c = Client(s, tls: true);
        await c.Connect();
        Assert.Equal(FtpStatus.Success, await c.UploadBytes([9, 8, 7], "/tls.bin"));
        Assert.Equal(new byte[] { 9, 8, 7 }, await c.DownloadBytes("/tls.bin", CancellationToken.None));
        var session = Assert.Single(s.Server.Sessions);
        Assert.True(session.Tls);
        Assert.Equal("ali", session.User);
    }

    [Fact]
    public async Task Non_lan_without_tls_is_refused()
    {
        await using var s = await TestServer.StartAsync(isLan: _ => false);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw) Assert.StartsWith("534", await raw.SendAsync("USER ali"));
        await using var c = Client(s, tls: true);
        await c.Connect();
        await c.GetListing("/");
        Assert.True(c.IsConnected);
    }

    [Fact]
    public async Task Pasv_reports_control_connection_address()
    {
        await using var s = await TestServer.StartAsync(o => o.BindAddress = IPAddress.Any);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        var reply = await raw.SendAsync("PASV");
        Assert.StartsWith("227", reply);
        Assert.Contains("(127,0,0,1,", reply);
    }

    [Fact]
    public async Task Unicode_names_list_and_transfer()
    {
        await using var s = await TestServer.StartAsync();
        string[] names = ["lagu raya 2026.mp3", "ジ.txt", "😀.bin"];
        await using var c = Client(s);
        await c.Connect();
        foreach (var n in names) Assert.Equal(FtpStatus.Success, await c.UploadBytes(System.Text.Encoding.UTF8.GetBytes(n), "/" + n));
        var listed = (await c.GetListing("/")).Select(i => i.Name).ToHashSet();
        foreach (var n in names)
        {
            Assert.Contains(n, listed);
            Assert.Equal(n, System.Text.Encoding.UTF8.GetString(await c.DownloadBytes("/" + n, CancellationToken.None)));
            Assert.True(File.Exists(s.Root.Combine(n)));
        }
    }

    [Fact]
    public async Task Kick_closes_session()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        var id = Assert.Single(s.Server.Sessions).Id;
        s.Server.Kick(id);
        await Task.Delay(200);
        await Assert.ThrowsAnyAsync<IOException>(async () => { await raw.SendAsync("NOOP"); await raw.SendAsync("NOOP"); });
    }

    /// <summary>A session whose connection has been ended by the server: the next command fails (closed) or the
    /// socket is gone.</summary>
    private static async Task AssertClosedAsync(RawFtp raw)
    {
        await Task.Delay(200);
        await Assert.ThrowsAnyAsync<IOException>(async () => { await raw.SendAsync("NOOP"); await raw.SendAsync("NOOP"); });
    }

    [Fact]
    public async Task Removing_a_user_ends_its_live_sessions()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        Assert.Single(s.Server.Sessions);

        Assert.True(s.Users.Remove(TestServer.User));
        await AssertClosedAsync(raw);
        Assert.Empty(s.Server.Sessions);
        Assert.Contains(s.Activity, a => a.Contains("Kicked ali") && a.Contains("account changed"));
    }

    [Fact]
    public async Task Renaming_a_user_ends_the_old_sessions_and_only_the_new_name_can_log_in()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();

        s.Users.Rename(TestServer.User, "bob", TestServer.Pass, s.Root.Path, readOnly: false);
        await AssertClosedAsync(raw);
        Assert.Empty(s.Server.Sessions);

        var (old, _) = await RawFtp.ConnectAsync(s.Port);
        using var _o = old;
        Assert.StartsWith("530", await old.LoginAsync(TestServer.User, TestServer.Pass));
        var (bob, _) = await RawFtp.ConnectAsync(s.Port);
        using var _b = bob;
        Assert.StartsWith("230", await bob.LoginAsync("bob", TestServer.Pass));
    }

    [Fact]
    public async Task Changing_a_users_folder_or_rights_ends_its_live_sessions()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();

        s.Users.AddOrUpdate(TestServer.User, TestServer.Pass, s.Root.Path, readOnly: true); // made read-only while logged in
        await AssertClosedAsync(raw);
        Assert.Empty(s.Server.Sessions);
    }

    [Fact]
    public async Task A_loaded_server_that_is_stopped_no_longer_follows_the_user_store()
    {
        var s = await TestServer.StartAsync();
        await s.Server.StopAsync();
        // No listener is left to kick; a later edit must not throw on the old instance's subscription.
        s.Users.Remove(TestServer.User);
        await s.DisposeAsync();
    }

    private sealed class NoAdapters : IAdapterLookup
    {
        public AdapterInfo? AdapterFor(IPAddress local) => null;
    }

    /// <summary>Nothing (not even loopback) is trusted: loopback connections hit the untrusted refusal.</summary>
    private static NetworkTrust NothingTrusted() => new(new NoAdapters()) { TreatLoopbackAsLocal = false };

    private static async Task RefusedAsync(int port)
    {
        var (raw, greeting) = await RawFtp.ConnectAsync(port);
        using (raw) Assert.StartsWith("421", greeting);
    }

    [Fact]
    public async Task Repeated_untrusted_refusals_log_one_line_per_address_and_minute()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var s = await TestServer.StartAsync(o => { o.Time = clock; o.Trust = NothingTrusted(); });
        for (var i = 0; i < 5; i++) await RefusedAsync(s.Port);
        Assert.Single(s.Activity, a => a.Contains("untrusted network")); // five connections, one line

        clock.Advance(Ferry.Core.Server.FtpServer.RefusalLogWindow + TimeSpan.FromSeconds(1));
        await RefusedAsync(s.Port);
        var lines = s.Activity.Where(a => a.Contains("untrusted network")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("4 more since that address's last line", lines[1]);
    }

    [Fact]
    public async Task Untrusted_refusals_from_many_addresses_stop_at_the_global_cap()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        await using var s = await TestServer.StartAsync(o => { o.Time = clock; o.Trust = NothingTrusted(); });
        const string why = "untrusted network (Server accepts only this PC, home networks and Tailscale)";
        for (var i = 1; i <= 15; i++)
            s.Server.LogUntrustedRefusal(new IPEndPoint(IPAddress.Parse($"198.51.100.{i}"), 50000), why);
        Assert.Equal(Ferry.Core.Server.FtpServer.MaxRefusalLinesPerWindow, s.Activity.Count(a => a.Contains("Refused")));

        // The next window: an address that was left out gets its line, with the count folded in.
        clock.Advance(Ferry.Core.Server.FtpServer.RefusalLogWindow + TimeSpan.FromSeconds(1));
        s.Server.LogUntrustedRefusal(new IPEndPoint(IPAddress.Parse("198.51.100.11"), 50001), why);
        var last = s.Activity.Last(a => a.Contains("Refused"));
        Assert.Contains("198.51.100.11", last);
        Assert.Contains("(1 more since that address's last line)", last);
    }

    [Fact]
    public async Task LegacyMode_hides_mlsd()
    {
        await using var s = await TestServer.StartAsync(o => o.LegacyMode = true);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        var feat = await raw.SendAsync("FEAT");
        Assert.DoesNotContain("MLS", feat);
        Assert.DoesNotContain("EPSV", feat);
        Assert.StartsWith("502", await raw.SendAsync("MLSD"));
        Assert.StartsWith("502", await raw.SendAsync("EPSV"));
    }

    [Fact]
    public async Task Normal_mode_advertises_mlst_and_utf8()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        var feat = await raw.SendAsync("FEAT");
        Assert.Contains("MLST", feat);
        Assert.Contains("UTF8", feat);
        Assert.Contains("AUTH TLS", feat);
    }

    [Fact]
    public async Task Commands_before_login_are_refused()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("530", await raw.SendAsync("PWD"));
        Assert.StartsWith("530", await raw.SendAsync("LIST"));
    }

    [Fact]
    public async Task Pasv_skips_ports_already_taken_by_other_programs()
    {
        await using var s = await TestServer.StartAsync();
        // Occupy the first 30 ports of the range (like Windows/Hyper-V excluded ranges do).
        var blockers = new List<System.Net.Sockets.TcpListener>();
        for (var port = s.Options.PassiveFirst; port < s.Options.PassiveFirst + 30; port++)
        {
            try { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port); l.Start(); blockers.Add(l); }
            catch (System.Net.Sockets.SocketException) { }
        }
        try
        {
            var (raw, _) = await RawFtp.ConnectAsync(s.Port);
            using var _r = raw;
            await raw.LoginAsync();
            for (var i = 0; i < 3; i++) Assert.StartsWith("227", await raw.SendAsync("PASV"));
        }
        finally { foreach (var b in blockers) b.Stop(); }
    }

    [Fact]
    public async Task Many_small_transfers_do_not_exhaust_a_small_port_range()
    {
        await using var s = await TestServer.StartAsync(o => o.PassiveLast = o.PassiveFirst + 19);
        File.WriteAllBytes(s.Root.Combine("small.bin"), new byte[100]);
        await using var c = Client(s);
        await c.Connect();
        for (var i = 0; i < 150; i++)
            Assert.Equal(100, (await c.DownloadBytes("/small.bin", CancellationToken.None)).Length);
    }

    private static int ParsePasvPort(string reply)
    {
        var nums = reply[(reply.IndexOf('(') + 1)..reply.IndexOf(')')].Split(',').Select(int.Parse).ToArray();
        return nums[4] * 256 + nums[5];
    }

    [Fact]
    public async Task Stalled_upload_is_aborted_and_file_released()
    {
        await using var s = await TestServer.StartAsync(o => o.DataTimeout = TimeSpan.FromSeconds(1));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        await raw.SendAsync("TYPE I");
        var port = ParsePasvPort(await raw.SendAsync("PASV"));
        using var data = new System.Net.Sockets.TcpClient();
        await data.ConnectAsync("127.0.0.1", port);
        Assert.StartsWith("150", await raw.SendAsync("STOR stall.bin"));
        await data.GetStream().WriteAsync(new byte[1000]);
        // ...and then the client goes silent without closing (Wi-Fi dropped).
        var reply = raw.ReadAsync(); // final reply comes when the server gives up
        var finished = await Task.WhenAny(reply, Task.Delay(10_000)) == reply;
        Assert.True(finished, "server never gave up on the stalled upload");
        Assert.StartsWith("426", await reply);
        await Task.Delay(300);
        using (File.Open(s.Root.Combine("stall.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } // not locked any more
    }

    [Fact]
    public async Task Pasv_advertises_external_address_to_non_lan_clients()
    {
        await using var s = await TestServer.StartAsync(o => { o.PassiveAddress = IPAddress.Parse("203.0.113.5"); o.RequireTlsForNonLan = false; }, isLan: _ => false);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        Assert.Contains("(203,0,113,5,", await raw.SendAsync("PASV"));
    }

    [Fact]
    public async Task Pasv_keeps_local_address_for_lan_clients_even_with_external_address_set()
    {
        await using var s = await TestServer.StartAsync(o => o.PassiveAddress = IPAddress.Parse("203.0.113.5"));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        Assert.Contains("(127,0,0,1,", await raw.SendAsync("PASV"));
    }

    [Fact]
    public async Task Per_ip_connection_limit()
    {
        await using var s = await TestServer.StartAsync(o => o.MaxConnectionsPerIp = 2);
        var (a, ga) = await RawFtp.ConnectAsync(s.Port);
        var (b, gb) = await RawFtp.ConnectAsync(s.Port);
        var (c, gc) = await RawFtp.ConnectAsync(s.Port);
        using (a) using (b) using (c)
        {
            Assert.StartsWith("220", ga);
            Assert.StartsWith("220", gb);
            Assert.StartsWith("421", gc);
        }
    }

    [Fact]
    public async Task Unauthenticated_session_is_closed_after_login_timeout_even_with_noop()
    {
        await using var s = await TestServer.StartAsync(o => o.LoginTimeout = TimeSpan.FromSeconds(1));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            for (var i = 0; i < 20; i++) { await raw.SendAsync("NOOP"); await Task.Delay(200); }
        });
    }

    [Fact]
    public async Task Stalled_tls_handshake_is_dropped()
    {
        await using var s = await TestServer.StartAsync(o => o.LoginTimeout = TimeSpan.FromSeconds(1));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("234", await raw.SendAsync("AUTH TLS"));
        // never start the handshake
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (s.Server.Sessions.Count > 0 && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(50);
        Assert.Empty(s.Server.Sessions);
    }
}
