using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Ferry.Core.Remote;
using Ferry.Core.Server;
using Ferry.Core.Sites;
using Ferry.Screen.Auth;
using Ferry.Screen.Host;
using Ferry.Screen.Protocol;
using Ferry.Screen.Tests.TestUtil;
using Ferry.Screen.Viewer;

namespace Ferry.Screen.Tests;

/// <summary>Handshake edges: a viewer that speaks another protocol version is told why, and a host that goes quiet
/// cannot leave the viewer stuck on "Connecting…".</summary>
public class ScreenHandshakeTests
{
    private sealed class TrustAll : ICertificateTrust
    {
        public Task<bool> ConfirmUnknownAsync(string host, string fingerprintSha256) => Task.FromResult(true);
    }

    private static readonly ScreenCredentials Password = new(ScreenHost.User, ScreenHost.Pass, null);

    [Fact]
    public async Task A_viewer_speaking_another_protocol_version_gets_a_Bye()
    {
        await using var h = await ScreenHost.StartAsync();
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", h.Server.Port);
        await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "127.0.0.1",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        });
        await ScreenCodec.WriteAsync(ssl, new Hello(ScreenProtocol.Version + 7, "OldViewer", new byte[65]), CancellationToken.None);
        var reply = await ScreenCodec.ReadAsync(ssl, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var bye = Assert.IsType<Bye>(reply);
        Assert.Contains("protocol version", bye.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(h.Activity, line => line.Contains("another protocol version", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, h.Server.Stats?.Sent ?? 0); // no picture ever started
    }

    [Fact]
    public async Task A_host_that_never_answers_the_hello_times_out_the_connect()
    {
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var host = Task.Run(async () =>
        {
            try
            {
                using var tcp = await listener.AcceptTcpClientAsync(stop.Token);
                await using var ssl = new SslStream(tcp.GetStream());
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, stop.Token);
                await ScreenCodec.ReadAsync(ssl, stop.Token); // Hello, then silence
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (Exception) { /* closed by the test */ }
        });

        await using var client = new ScreenClient("127.0.0.1", port, null, new TrustAll(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop", connectTimeout: TimeSpan.FromMilliseconds(400));
        var sw = Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(Password, null, stop.Token));
        Assert.Contains("no answer", e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        stop.Cancel();
        listener.Stop();
        await host;
    }

    [Fact]
    public async Task A_host_that_stops_answering_after_the_auth_response_times_out_the_handshake()
    {
        var cert = CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx"));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var host = Task.Run(async () =>
        {
            try
            {
                using var tcp = await listener.AcceptTcpClientAsync(stop.Token);
                await using var ssl = new SslStream(tcp.GetStream());
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, stop.Token);
                await ScreenCodec.ReadAsync(ssl, stop.Token); // Hello
                await ScreenCodec.WriteAsync(ssl, new AuthChallenge(RandomNumberGenerator.GetBytes(32), ["password"]), stop.Token);
                await ScreenCodec.ReadAsync(ssl, stop.Token); // AuthResponse
                await ScreenCodec.WriteAsync(ssl, new Waiting(), stop.Token);
                await Task.Delay(Timeout.Infinite, stop.Token); // never answers
            }
            catch (Exception) { /* closed by the test */ }
        });

        await using var client = new ScreenClient("127.0.0.1", port, null, new TrustAll(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop", handshakeTimeout: TimeSpan.FromMilliseconds(400));
        var sw = Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(Password, null, stop.Token));
        Assert.Contains("handshake", e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        stop.Cancel();
        listener.Stop();
        await host;
    }

    [Fact]
    public async Task The_approval_question_carries_the_saved_name_and_the_sign_in_method()
    {
        await using var h = await ScreenHost.StartAsync();
        var identity = DeviceIdentity.LoadOrCreate(new InMemorySecretStore());
        h.Approver.Answer = _ => Task.FromResult(Approval.AlwaysAllow);
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
            await v.ExpectStreamingAsync(await v.LoginAsync("password", ScreenHost.User, ScreenHost.Pass, name: "Ali's phone"));
        var sw = Stopwatch.StartNew();
        while (h.Server.Active != null && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);

        var first = Assert.Single(h.Approver.Requests);
        Assert.Equal("Ali's phone", first.DeviceName);
        Assert.Null(first.StoredName); // not paired yet: only its own word for it
        Assert.Equal("password", first.SignIn);
        Assert.Equal(ScreenHost.User, first.User);

        // Back again with the same key: the host knows the saved name, even when it calls itself something else now,
        // and it signs in with that key.
        h.Approver.Answer = _ => Task.FromResult(Approval.AllowOnce);
        await using (var v = await RawViewer.ConnectAsync(h.Server.Port, identity))
            await v.ExpectStreamingAsync(await v.LoginAsync("key", name: "Totally different"));
        var second = h.Approver.Requests.Last();
        Assert.Equal("Totally different", second.DeviceName);
        Assert.Equal("Ali's phone", second.StoredName);
        Assert.Equal("key", second.SignIn);
        Assert.Null(second.User);
    }

    [Fact]
    public async Task A_cancelled_connect_still_reports_cancelled_not_a_timeout()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await using var h = await ScreenHost.StartAsync(o => o.ApprovalTimeout = TimeSpan.FromSeconds(5));
        h.Approver.Answer = _ => new TaskCompletionSource<Approval>().Task; // the host user never answers: waiting
        await using var client = new ScreenClient("127.0.0.1", h.Server.Port, h.Fingerprint, new TrustAll(),
            DeviceIdentity.LoadOrCreate(new InMemorySecretStore()), "Laptop", handshakeTimeout: TimeSpan.FromSeconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(Password, null, stop.Token));
    }
}
