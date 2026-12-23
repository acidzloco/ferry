#if DEBUG
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Avalonia.Platform;
using Ferry.Core.Server;
using Ferry.Core.Storage;
using Ferry.Mobile.Services;
using Ferry.Screen.Host;
using Ferry.Screen.Viewer;

namespace Ferry.iOS;

/// <summary>What the simulator run in ios.yml checks: the device checks of the iPhone parts and a TLS connection. Debug builds only.</summary>
internal static class SelfTest
{
    public static async Task RunAsync()
    {
        var failed = 0;
        void Say(CheckResult r)
        {
            if (!r.Passed) failed++;
            Console.WriteLine($"SELF-TEST {(r.Passed ? "ok" : "FAILED")} {r.Name}: {r.Detail}");
        }
        var p = new ApplePlatform();
        Say(await Task.Run(() => DeviceChecks.Signer(() => p.DeviceKey)));
        Say(await Task.Run(() => DeviceChecks.Sealer(() => p.Secrets)));
        Say(await Task.Run(() => DeviceChecks.Storage(new LocalDiskFileSystem(), p.Storage.DiskRoots()[0].Path)));
        using (var s = AssetLoader.Open(new Uri("avares://Ferry.Mobile/Assets/check-clip.h264")))
        using (var clip = new MemoryStream())
        {
            await s.CopyToAsync(clip);
            Say(await Task.Run(() => DeviceChecks.Decoder(p.Decoder, clip.ToArray())));
            foreach (CoreVideo.CVPixelFormatType? wanted in new CoreVideo.CVPixelFormatType?[]
                { CoreVideo.CVPixelFormatType.CV32BGRA, CoreVideo.CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange, null })
            {
                using var d = new Platform.VideoToolboxDecoder { Wanted = wanted };
                var said = new List<string>();
                foreach (var u in AnnexB.AccessUnits(clip.ToArray()).Take(3))
                {
                    try { d.Decode(new EncodedFrame(0, AnnexB.HasIdr(u), u)); } catch (DecoderFailedException) { }
                    said.Add(d.Said);
                }
                Console.WriteLine($"SELF-TEST note video as {wanted?.ToString() ?? "any"}: {string.Join(" | ", said)}");
            }
        }
        Say(await DeviceChecks.Tone(p.Audio, TimeProvider.System));
        Say(await TlsAsync());
        Console.WriteLine($"SELF-TEST DONE failed={failed}");
    }

    private static async Task<CheckResult> TlsAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "self-test.pfx");
        try
        {
            using var cert = CertificateProvider.LoadOrCreate(path);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
            using var server = await accept;
            listener.Stop();
            using var serverTls = new SslStream(server.GetStream());
            var seen = "";
            using var clientTls = new SslStream(client.GetStream(), false, (_, c, _, _) => { seen = c == null ? "" : CertificateProvider.Fingerprint(c); return true; });
            const SslProtocols both = SslProtocols.Tls12 | SslProtocols.Tls13;
            await Task.WhenAll(
                serverTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert, EnabledSslProtocols = both }),
                clientTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "ferry", EnabledSslProtocols = both })).WaitAsync(TimeSpan.FromSeconds(10));
            var ok = seen == CertificateProvider.Fingerprint(cert);
            return new("TLS", ok, $"{clientTls.SslProtocol}, fingerprint {(ok ? "matches" : "differs")}.");
        }
        catch (Exception e) { return new("TLS", false, e.GetType().Name + ": " + e.Message); }
        finally { File.Delete(path); }
    }
}
#endif
