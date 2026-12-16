using System.Security.Authentication;
using Ferry.Core.Remote;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

public class ScreenClientTests
{
    private sealed class Trust(bool answer) : ICertificateTrust
    {
        public int Asked;
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) { Asked++; return Task.FromResult(answer); }
    }

    private static ScreenClient Client(ScreenHost h, string? pinned, ICertificateTrust trust, DeviceIdentity? id = null) =>
        new("127.0.0.1", h.Server.Port, pinned, trust, id ?? DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop");

    private static readonly ScreenCredentials Password = new(ScreenHost.User, ScreenHost.Pass, null);

    [Fact]
    public async Task Unknown_certificate_asks_and_declining_sends_nothing()
    {
        await using var h = await ScreenHost.StartAsync();
        var trust = new Trust(false);
        await using var c = Client(h, null, trust);
        await Assert.ThrowsAsync<AuthenticationException>(() => c.ConnectAsync(Password, null, CancellationToken.None));
        Assert.Equal(1, trust.Asked);
        await Task.Delay(200);
        Assert.Empty(h.Approver.Asked);
        Assert.DoesNotContain(h.Activity, a => a.Contains("login failed"));
    }

    [Fact]
    public async Task Accepting_an_unknown_certificate_reports_it_for_pinning()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, null, new Trust(true));
        await c.ConnectAsync(Password, null, CancellationToken.None);
        Assert.Equal(h.Fingerprint, c.AcceptedFingerprint);
    }

    [Fact]
    public async Task Pinned_mismatch_refuses_before_any_login()
    {
        await using var h = await ScreenHost.StartAsync();
        var trust = new Trust(true);
        await using var c = Client(h, "AA:BB", trust);
        var e = await Assert.ThrowsAsync<FingerprintMismatchException>(() => c.ConnectAsync(Password, null, CancellationToken.None));
        Assert.Equal(h.Fingerprint, e.Actual);
        Assert.Equal(0, trust.Asked);
        await Task.Delay(200);
        Assert.Empty(h.Approver.Asked);
    }

    [Fact]
    public async Task Code_then_always_allow_lets_the_device_back_in_by_key()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Mode = ScreenMode.OnlyAllowedDevices);
        h.Approver.Answer = _ => Task.FromResult(Approval.AlwaysAllow);
        var id = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        var statuses = new List<string>();
        await using (var c = Client(h, h.Fingerprint, new Trust(false), id))
            await c.ConnectAsync(new ScreenCredentials(null, null, h.Codes.Issue()), new Progress<string>(statuses.Add), CancellationToken.None);
        Assert.Contains(statuses, s => s.Contains("Waiting for the host"));
        await WaitUntil(() => h.Server.Active == null);

        await using var again = Client(h, h.Fingerprint, new Trust(false), id);
        var cfg = await again.ConnectAsync(new ScreenCredentials(null, null, null), null, CancellationToken.None);
        Assert.Equal(1920, cfg.Width);
        Assert.Single(h.Approver.Asked);
    }

    [Fact]
    public async Task No_credentials_and_not_paired_asks_for_them()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, h.Fingerprint, new Trust(false));
        await Assert.ThrowsAsync<ScreenCredentialsRequiredException>(() => c.ConnectAsync(new ScreenCredentials(null, null, null), null, CancellationToken.None));
    }

    [Fact]
    public async Task Deny_is_reported()
    {
        await using var h = await ScreenHost.StartAsync();
        h.Approver.Answer = _ => Task.FromResult(Approval.Deny);
        await using var c = Client(h, h.Fingerprint, new Trust(false));
        var e = await Assert.ThrowsAsync<ScreenRefusedException>(() => c.ConnectAsync(Password, null, CancellationToken.None));
        Assert.Contains("declined", e.Message);
    }

    [Fact]
    public async Task Frames_arrive_in_order_and_host_stop_ends_the_stream_with_its_reason()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, h.Fingerprint, new Trust(false));
        await c.ConnectAsync(Password, null, CancellationToken.None);
        long last = 0;
        var n = 0;
        var e = await Assert.ThrowsAsync<ScreenEndedException>(async () =>
        {
            await foreach (var f in c.FramesAsync(CancellationToken.None))
            {
                Assert.True(f.PtsMs > last);
                last = f.PtsMs;
                if (++n == 10) h.Server.StopSharing();
            }
        });
        Assert.Contains("stopped by host", e.Message);
    }

    [Fact]
    public async Task Slow_viewer_gets_frames_dropped_not_queued_and_stays_connected()
    {
        await using var h = await ScreenHost.StartAsync(o => o.IdleTimeout = TimeSpan.FromSeconds(3));
        await using var c = Client(h, h.Fingerprint, new Trust(false));
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync());
        await Task.Delay(4000); // the viewer is busy: no acks for 4 s, only heartbeats
        var stats = h.Server.Stats!;
        Assert.True(stats.Sent - stats.Acked <= 2, $"sent {stats.Sent}, acked {stats.Acked}");
        Assert.True(stats.Dropped > 10, $"dropped {stats.Dropped}");
        Assert.NotNull(h.Server.Active); // heartbeats kept it alive past the 3 s idle timeout
        Assert.NotEmpty(h.Log.Bitrates);
        Assert.True(h.Log.Bitrates.Last() < 4_000_000);

        // Catching up resumes with a keyframe (the decoder can't use frames after a gap).
        var deadline = TimeSpan.FromSeconds(10);
        Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(deadline));
        while (!frames.Current.Key) Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(deadline));
        Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(deadline)); // and keeps flowing after it
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > 5000) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
