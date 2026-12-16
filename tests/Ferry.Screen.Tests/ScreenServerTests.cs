using System.Net;
using System.Net.Sockets;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;

namespace Ferry.Screen.Tests;

public class ScreenServerTests
{
    private static async Task WaitUntil(Func<bool> condition, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    private sealed class NoAdapters : IAdapterLookup
    {
        public AdapterInfo? AdapterFor(IPAddress local) => null;
    }

    [Fact]
    public async Task Mode_off_does_not_listen()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Mode = ScreenMode.Off);
        Assert.False(h.Server.IsListening);
        Assert.Equal(0, h.Server.Port);
    }

    [Fact]
    public async Task Untrusted_network_is_closed_before_tls_and_nothing_captured()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Trust = new NetworkTrust(new NoAdapters()) { TreatLoopbackAsLocal = false });
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, h.Server.Port);
        var buf = new byte[16];
        var n = await tcp.GetStream().ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, n); // closed with no bytes, not even a TLS hello
        await WaitUntil(() => h.Activity.Any(a => a.StartsWith("Refused") && a.Contains("untrusted")));
        Assert.Empty(h.Log.Starts);
        Assert.Empty(h.Approver.Asked);
    }

    [Fact]
    public async Task Plain_bytes_without_tls_are_closed()
    {
        await using var h = await ScreenHost.StartAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, h.Server.Port);
        await tcp.GetStream().WriteAsync("HELLO PLAIN\r\n\r\n"u8.ToArray());
        var buf = new byte[4096];
        int n;
        do n = await tcp.GetStream().ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(10)); while (n > 0);
        Assert.Null(h.Server.Active);
        Assert.Empty(h.Log.Starts);
    }

    [Fact]
    public async Task Password_login_allow_once_streams_and_next_time_asks_again()
    {
        await using var h = await ScreenHost.StartAsync();
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
        {
            var cfg = await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
            Assert.Equal(1920, cfg.Width);
            Assert.True((await v.NextFrameAsync()).Key);
            Assert.False((await v.NextFrameAsync()).Key);
            Assert.Equal("Laptop", h.Server.Active!.Device);
        }
        await WaitUntil(() => h.Server.Active == null);
        Assert.Equal(1, h.Log.Stops);
        Assert.Empty(h.Allowed.Devices);
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
            await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        Assert.Equal(2, h.Approver.Asked.Count);
    }

    [Theory]
    [InlineData("password", "ali", "salah")]
    [InlineData("password", "nobody", "x")]
    [InlineData("code", null, "123456")]
    [InlineData("key", null, null)]
    [InlineData("magic", null, null)]
    public async Task Bad_logins_are_refused_without_asking_or_capturing(string method, string? user, string? secret)
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        var r = Assert.IsType<AuthResult>(await v.LoginAsync(method, user, secret));
        Assert.False(r.Ok);
        Assert.Empty(h.Approver.Asked);
        Assert.Empty(h.Log.Starts);
    }

    [Fact]
    public async Task Share_code_works_once()
    {
        await using var h = await ScreenHost.StartAsync();
        var code = h.Codes.Issue();
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port))
            await v.ExpectStreamingAsync(await v.LoginAsync("code", secret: code));
        await WaitUntil(() => h.Server.Active == null);
        await using var again = await RawViewer.ConnectAsync(h.Server.Port);
        Assert.False(Assert.IsType<AuthResult>(await again.LoginAsync("code", secret: code)).Ok);
    }

    [Fact]
    public async Task Signature_for_another_host_is_refused_even_with_the_right_password()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.Send(new Hello(ScreenProtocol.Version, "Laptop", v.Identity.PublicKey));
        var challenge = Assert.IsType<AuthChallenge>(await v.Read());
        await v.Send(new AuthResponse("password", ScreenHost.User, ScreenHost.Pass, v.Identity.Sign(challenge.Nonce, "AA:BB")));
        Assert.False(Assert.IsType<AuthResult>(await v.Read()).Ok);
        Assert.Empty(h.Approver.Asked);
    }

    [Fact]
    public async Task Five_failures_block_the_address()
    {
        await using var h = await ScreenHost.StartAsync();
        for (var i = 0; i < 5; i++)
        {
            await using var bad = await RawViewer.ConnectAsync(h.Server.Port);
            await bad.LoginAsync("password", ScreenHost.User, "salah");
        }
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.Send(new Hello(ScreenProtocol.Version, "Laptop", v.Identity.PublicKey));
        var r = Assert.IsType<AuthResult>(await v.Read()); // blocked before any challenge, even with the right password
        Assert.False(r.Ok);
        Assert.Contains("Too many", r.Reason);
    }

    [Fact]
    public async Task Deny_refuses_and_never_captures()
    {
        await using var h = await ScreenHost.StartAsync();
        h.Approver.Answer = _ => Task.FromResult(Approval.Deny);
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        Assert.IsType<Waiting>(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        var r = Assert.IsType<AuthResult>(await v.Read());
        Assert.False(r.Ok);
        Assert.Empty(h.Log.Starts);
        Assert.Null(h.Server.Active);
    }

    [Fact]
    public async Task Unanswered_approval_times_out_as_deny()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ApprovalTimeout = TimeSpan.FromMilliseconds(300));
        h.Approver.Answer = _ => new TaskCompletionSource<Approval>().Task; // host user is away
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        Assert.IsType<Waiting>(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        Assert.False(Assert.IsType<AuthResult>(await v.Read(5)).Ok);
        Assert.Empty(h.Log.Starts);
    }

    [Fact]
    public async Task Always_allow_pairs_the_device()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Mode = ScreenMode.OnlyAllowedDevices);
        h.Approver.Answer = _ => Task.FromResult(Approval.AlwaysAllow);
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
            await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, name: "Laptop\u0007\r\nAllow"));
        var paired = Assert.Single(h.Allowed.Devices);
        Assert.Equal("LaptopAllow", paired.Name);
        await WaitUntil(() => h.Server.Active == null);

        // Paired + "Only my allowed devices": no dialog.
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
        {
            var first = await v.LoginAsync("key");
            Assert.IsNotType<Waiting>(first);
            await v.ExpectStreamingAsync(first);
        }
        Assert.Single(h.Approver.Asked);
    }

    [Fact]
    public async Task Ask_every_time_asks_paired_devices_too()
    {
        await using var h = await ScreenHost.StartAsync();
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        h.Allowed.Add("Laptop", identity.PublicKey);
        await using var v = await RawViewer.ConnectAsync(h.Server.Port, identity);
        Assert.IsType<Waiting>(await v.LoginAsync("key"));
        Assert.Single(h.Approver.Asked);
    }

    [Fact]
    public async Task Second_viewer_is_busy()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var a = await RawViewer.ConnectAsync(h.Server.Port);
        await a.ExpectStreamingAsync(await a.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        await using var b = await RawViewer.ConnectAsync(h.Server.Port);
        await b.Send(new Hello(ScreenProtocol.Version, "Other", b.Identity.PublicKey));
        Assert.Equal("busy", Assert.IsType<Bye>(await b.Read()).Reason);
        await WaitUntil(() => h.Activity.Any(x => x.Contains("busy")));
        await a.NextFrameAsync(); // the first one keeps streaming
    }

    [Fact]
    public async Task Killed_viewer_releases_capture()
    {
        await using var h = await ScreenHost.StartAsync();
        var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        await v.NextFrameAsync();
        v.Kill();
        await WaitUntil(() => h.Server.Active == null && h.Log.Stops == 1, 4000);
    }

    [Fact]
    public async Task Silent_viewer_is_dropped_after_the_idle_timeout()
    {
        await using var h = await ScreenHost.StartAsync(o => o.IdleTimeout = TimeSpan.FromSeconds(1));
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        // Wi-Fi gone: the viewer neither reads nor acks.
        await WaitUntil(() => h.Server.Active == null && h.Log.Stops == 1, 4000);
        Assert.Contains(h.Activity, a => a.Contains("ended") && a.Contains("no response"));
        Assert.DoesNotContain(h.Activity, a => a.Contains(ScreenHost.Pass));
    }

    [Fact]
    public async Task Revoking_the_device_ends_its_stream_at_once()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Mode = ScreenMode.OnlyAllowedDevices);
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        var d = h.Allowed.Add("Laptop", identity.PublicKey);
        await using var v = await RawViewer.ConnectAsync(h.Server.Port, identity);
        await v.ExpectStreamingAsync(await v.LoginAsync("key"));
        await v.NextFrameAsync();
        h.Allowed.Revoke(d.Id);
        await WaitUntil(() => h.Server.Active == null && h.Log.Stops == 1, 2000);
        await Assert.ThrowsAnyAsync<Exception>(async () => { while (true) await v.NextFrameAsync(); });
    }

    [Fact]
    public async Task Stop_sharing_says_bye()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        await v.NextFrameAsync();
        h.Server.StopSharing();
        var e = await Assert.ThrowsAsync<IOException>(async () => { while (true) await v.NextFrameAsync(); });
        Assert.Contains("stopped by host", e.Message);
        await WaitUntil(() => h.Log.Stops == 1);
    }

    [Fact]
    public async Task Switching_off_ends_the_session_and_stops_listening()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        await h.Server.ApplyModeAsync(ScreenMode.Off);
        Assert.False(h.Server.IsListening);
        await WaitUntil(() => h.Server.Active == null && h.Log.Stops == 1);
    }

    [Fact]
    public async Task Changing_scope_mid_session_sends_new_config_and_a_keyframe()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var v = await RawViewer.ConnectAsync(h.Server.Port);
        await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass));
        await v.NextFrameAsync();
        h.Server.SetScope(new ScreenScope(1));
        VideoConfig? cfg = null;
        while (cfg == null)
        {
            var m = await v.Read();
            if (m is VideoConfig c) cfg = c;
            else if (m is Frame f) await v.Send(new Ack(f.PtsMs));
        }
        Assert.Equal(1001, cfg.Width);
        Assert.True((await v.NextFrameAsync()).Key);
        Assert.Equal(2, h.Log.Starts.Count);
        Assert.Equal(1, h.Log.Stops); // the old capture was released
    }
}
