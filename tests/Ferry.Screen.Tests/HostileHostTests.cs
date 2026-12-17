using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Protocol;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

/// <summary>A host that ignores acks and floods frames: the viewer's memory stays bounded and it recovers.</summary>
public class HostileHostTests
{
    private sealed class TrustAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    [Fact]
    public async Task A_host_that_ignores_acks_cannot_exhaust_the_viewers_memory()
    {
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var fromViewer = new ConcurrentQueue<ScreenMessage>();
        var flooded = new TaskCompletionSource();
        var keyframeAsked = new TaskCompletionSource();
        const int FrameCount = 600, FrameBytes = 256 * 1024; // 150 MB offered

        var host = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(stop.Token);
            await using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = cert,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, stop.Token);
            await ScreenCodec.ReadAsync(ssl, stop.Token); // Hello
            await ScreenCodec.WriteAsync(ssl, new AuthChallenge(RandomNumberGenerator.GetBytes(32), ["key"]), stop.Token);
            await ScreenCodec.ReadAsync(ssl, stop.Token); // AuthResponse
            await ScreenCodec.WriteAsync(ssl, new VideoConfig("h264", 1280, 720, 30, 4_000_000), stop.Token);
            var reads = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var m = await ScreenCodec.ReadAsync(ssl, stop.Token);
                        fromViewer.Enqueue(m);
                        if (m is RequestKeyframe) keyframeAsked.TrySetResult();
                    }
                }
                catch (Exception) { /* closed */ }
            });
            for (var i = 0; i < FrameCount; i++)
                await ScreenCodec.WriteAsync(ssl, new Frame(i * 33L, i == 0, new byte[FrameBytes]), stop.Token); // no waiting for acks
            flooded.TrySetResult();
            await keyframeAsked.Task.WaitAsync(stop.Token);
            await ScreenCodec.WriteAsync(ssl, new Frame(FrameCount * 33L, true, new byte[1000]), stop.Token);
            await Task.Delay(Timeout.Infinite, stop.Token).ContinueWith(_ => { });
            await reads;
        });

        await using var client = new ScreenClient("127.0.0.1", port, null, new TrustAll(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop");
        await client.ConnectAsync(new ScreenCredentials(null, null, null), null, stop.Token);
        await flooded.Task.WaitAsync(stop.Token);
        await Task.Delay(500, stop.Token); // let the reader take in what's on the wire
        Assert.True(client.Inbox.QueuedBytes <= FrameInbox.DefaultMaxBytes, $"{client.Inbox.QueuedBytes} bytes queued");
        Assert.True(client.Inbox.DroppedFrames > 0);

        // The viewer starts decoding: it acks through what was dropped, asks for a keyframe, and carries on from it.
        long lastPts = -1;
        await foreach (var f in client.FramesAsync(stop.Token))
        {
            lastPts = f.PtsMs;
            if (f.Key && f.PtsMs == FrameCount * 33L) break;
        }
        Assert.Equal(FrameCount * 33L, lastPts);
        Assert.Contains(fromViewer, m => m is RequestKeyframe);
        Assert.Contains(fromViewer, m => m is Ack a && a.PtsMs >= (FrameCount - 1) * 33L);
        await stop.CancelAsync();
        listener.Stop();
    }
}
