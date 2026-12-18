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

    private static ScreenClient Client(ScreenHost h, string? pinned, ICertificateTrust trust, IDeviceSigner? id = null, bool wantAudio = false) =>
        new("127.0.0.1", h.Server.Port, pinned, trust, id ?? DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop", wantAudio);

    [Fact]
    public async Task Audio_arrives_while_the_consumer_is_still_decoding()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using var c = Client(h, h.Fingerprint, new Trust(true), wantAudio: true);
        var audio = new System.Collections.Concurrent.ConcurrentQueue<Ferry.Screen.Protocol.Audio>();
        var states = new List<bool>();
        c.AudioReceived += audio.Enqueue;
        c.AudioStateChanged += s => states.Add(s.On);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync()); // "decoding" frame 1: frame 2 is never asked for
        await WaitUntil(() => audio.Count >= 5);   // ordering, not timing: sound came in while video was held
        Assert.Equal([true], states);
    }

    [Fact]
    public async Task Frames_are_still_acked_only_after_the_consumer_takes_them()
    {
        await using var h = await ScreenHost.StartAsync();
        await using var c = Client(h, h.Fingerprint, new Trust(true), wantAudio: true);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync());
        await WaitUntil(() => h.Server.Stats?.Sent >= 3); // more frames have arrived and are waiting
        Assert.Equal(0, h.Server.Stats!.Acked);
        Assert.True(await frames.MoveNextAsync());
        await WaitUntil(() => h.Server.Stats?.Acked >= 1);
    }

    [Fact]
    public async Task New_viewer_with_an_old_host_streams_without_sound()
    {
        await using var h = await ScreenHost.StartAsync(o => { o.ShareSound = true; o.SendAudio = false; });
        await using var c = Client(h, h.Fingerprint, new Trust(true), wantAudio: true);
        var heard = 0;
        c.AudioReceived += _ => Interlocked.Increment(ref heard);
        c.AudioStateChanged += _ => Interlocked.Increment(ref heard);
        await c.ConnectAsync(Password, null, CancellationToken.None);
        var n = 0;
        await foreach (var _ in c.FramesAsync(CancellationToken.None)) if (++n == 15) break;
        Assert.Equal(0, heard);
    }

    [Fact]
    public async Task Hello_advertises_audio_only_when_asked()
    {
        await using var h = await ScreenHost.StartAsync(o => o.ShareSound = true);
        await using (var quiet = Client(h, h.Fingerprint, new Trust(true)))
            await quiet.ConnectAsync(Password, null, CancellationToken.None);
        await WaitUntil(() => h.Server.Active == null);
        await using (var loud = Client(h, h.Fingerprint, new Trust(true), wantAudio: true))
            await loud.ConnectAsync(Password, null, CancellationToken.None);
        Assert.Equal([false, true], h.Approver.WithSound.ToArray());
    }

    private static readonly ScreenCredentials Password = new(ScreenHost.User, ScreenHost.Pass, null);

    [Fact]
    public async Task The_viewer_hears_when_the_host_screen_is_locked_and_back()
    {
        await using var h = await ScreenHost.StartAsync(o => o.UnavailableTimeout = TimeSpan.FromSeconds(5));
        await using var c = Client(h, h.Fingerprint, new Trust(true));
        var paused = new List<bool>();
        c.PausedChanged += paused.Add;
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync());
        h.Log.Unavailable = true;
        // Keep pulling, as a viewer does: the notes come in order behind any frames already on the way.
        var pulling = Task.Run(async () => { while (paused.Count < 2 && await frames.MoveNextAsync()) { } });
        await WaitUntil(() => paused.Count == 1);
        h.Log.Unavailable = false;
        await WaitUntil(() => paused.Count == 2);
        await pulling.WaitAsync(TimeSpan.FromSeconds(5)); // a picture follows the "back" note
        Assert.Equal([true, false], paused);
    }

    [Fact]
    public async Task A_host_that_never_sends_paused_streams_as_before()
    {
        // Stands in for a Ferry 0.5 host: it ignores the feature.
        await using var h = await ScreenHost.StartAsync(o => { o.UnavailableTimeout = TimeSpan.FromSeconds(5); o.SendPaused = false; });
        await using var c = Client(h, h.Fingerprint, new Trust(true));
        var paused = new List<bool>();
        c.PausedChanged += paused.Add;
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync());
        h.Log.Unavailable = true;
        await WaitUntil(() => h.Activity.Any(a => a.Contains("picture paused")));
        h.Log.Unavailable = false;
        Assert.True(await frames.MoveNextAsync());
        Assert.Empty(paused);
    }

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

    /// <summary>Signs like the Android Keystore does (DER), converted to what the host verifies.</summary>
    private sealed class DerSigner : IDeviceSigner
    {
        private readonly System.Security.Cryptography.ECDsa _key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();
        public byte[] Sign(ReadOnlySpan<byte> nonce, string hostFingerprint) => EcdsaSignature.DerToP1363(
            _key.SignData(ChannelBinding.SignedData(nonce, hostFingerprint), System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task A_der_signer_logs_in_by_key_after_always_allow()
    {
        await using var h = await ScreenHost.StartAsync(o => o.Mode = ScreenMode.OnlyAllowedDevices);
        h.Approver.Answer = _ => Task.FromResult(Approval.AlwaysAllow);
        var id = new DerSigner();
        await using (var c = Client(h, h.Fingerprint, new Trust(false), id))
            await c.ConnectAsync(new ScreenCredentials(null, null, h.Codes.Issue()), null, CancellationToken.None);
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
    public async Task A_stalled_viewer_holds_only_a_short_window_and_stays_connected()
    {
        await using var h = await ScreenHost.StartAsync(o => o.IdleTimeout = TimeSpan.FromSeconds(3));
        await using var c = Client(h, h.Fingerprint, new Trust(false));
        await c.ConnectAsync(Password, null, CancellationToken.None);
        await using var frames = c.FramesAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync());
        await Task.Delay(4000); // the viewer is busy: no acks for 4 s, only heartbeats
        var stats = h.Server.Stats!;
        // 20 fps -> a window of 5 frames (~250 ms); nothing more is even captured until the viewer acks.
        Assert.True(stats.Sent - stats.Acked <= 5, $"sent {stats.Sent}, acked {stats.Acked}");
        Assert.True(stats.Sent <= 6, $"sent {stats.Sent}");
        Assert.NotNull(h.Server.Active); // heartbeats kept it alive past the 3 s idle timeout

        // Catching up: frames keep flowing (nothing was lost, so no keyframe is needed), and the 4 s ack lag lowers the rate.
        var deadline = TimeSpan.FromSeconds(10);
        for (var i = 0; i < 20; i++) Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(deadline));
        await WaitUntil(() => !h.Log.Bitrates.IsEmpty);
        Assert.True(h.Log.Bitrates.Last() < 4_000_000);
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
