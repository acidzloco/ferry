using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>The FTP server's Logbook reports: sign-ins, refusals and files with their size and direction — reports
/// only, the replies and the session behave exactly as before.</summary>
public class FtpReportTests
{
    private static async Task UntilAsync(Func<bool> done, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_sign_in_is_reported_with_how_it_signed_in()
    {
        await using var s = await TestServer.StartAsync();
        var signs = new ConcurrentQueue<FtpSignInReport>();
        s.Server.SignIn += signs.Enqueue;

        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw) Assert.StartsWith("230", await raw.LoginAsync());

        await UntilAsync(() => !signs.IsEmpty);
        var report = Assert.Single(signs);
        Assert.Equal(FtpSignInResult.SignedIn, report.Result);
        Assert.Equal(TestServer.User, report.User);
        Assert.Equal("127.0.0.1", report.From.ToString());
        Assert.Equal("plain", report.Detail);
    }

    [Fact]
    public async Task A_wrong_password_is_reported_as_refused_and_never_reports_the_password()
    {
        await using var s = await TestServer.StartAsync();
        var signs = new ConcurrentQueue<FtpSignInReport>();
        s.Server.SignIn += signs.Enqueue;

        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw)
        {
            await raw.SendAsync("USER " + TestServer.User);
            Assert.StartsWith("530", await raw.SendAsync("PASS Wr0ng-Guess!q9"));
        }

        await UntilAsync(() => !signs.IsEmpty);
        var report = Assert.Single(signs);
        Assert.Equal(FtpSignInResult.Refused, report.Result);
        Assert.Equal(TestServer.User, report.User);
        Assert.Equal("login incorrect", report.Detail);
        Assert.DoesNotContain("Wr0ng", report.ToString());
    }

    [Fact]
    public async Task An_untrusted_network_is_reported_as_refused()
    {
        await using var s = await TestServer.StartAsync(o => o.AcceptFrom = AcceptFrom.Trusted, isLan: _ => false); // outside the house network
        var signs = new ConcurrentQueue<FtpSignInReport>();
        s.Server.SignIn += signs.Enqueue;

        var (raw, greeting) = await RawFtp.ConnectAsync(s.Port);
        using (raw) Assert.StartsWith("421", greeting);

        await UntilAsync(() => !signs.IsEmpty);
        var report = Assert.Single(signs);
        Assert.Equal(FtpSignInResult.Refused, report.Result);
        Assert.Null(report.User);
        Assert.Contains("untrusted network", report.Detail);
    }

    [Fact]
    public async Task An_upload_and_a_download_are_reported_with_their_size_and_direction()
    {
        await using var s = await TestServer.StartAsync();
        var reports = new ConcurrentQueue<FtpTransferReport>();
        s.Server.Transfer += reports.Enqueue;
        File.WriteAllBytes(s.Root.Combine("back.bin"), new byte[2048]);

        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw)
        {
            Assert.StartsWith("230", await raw.LoginAsync());

            // Upload: client -> this PC.
            var up = await raw.PasvAsync();
            using (var data = new TcpClient())
            {
                await data.ConnectAsync(up);
                Assert.StartsWith("150", await raw.SendAsync("STOR notes.bin"));
                await data.GetStream().WriteAsync(new byte[1500]);
                data.Client.Shutdown(SocketShutdown.Send);
                Assert.StartsWith("226", await raw.ReadAsync());
            }

            // Download: this PC -> client.
            var down = await raw.PasvAsync();
            using (var data = new TcpClient())
            {
                await data.ConnectAsync(down);
                Assert.StartsWith("150", await raw.SendAsync("RETR back.bin"));
                using var got = new MemoryStream();
                await data.GetStream().CopyToAsync(got);
                Assert.Equal(2048, got.Length);
                Assert.StartsWith("226", await raw.ReadAsync());
            }
        }

        await UntilAsync(() => reports.Count == 2);
        var toServer = reports.Single(r => r.Upload);
        Assert.Equal(TestServer.User, toServer.User);
        Assert.Equal("127.0.0.1", toServer.From.ToString());
        Assert.Equal("/notes.bin", toServer.Path);
        Assert.Equal(1500, toServer.Bytes);
        Assert.True(toServer.Ok);
        var fromServer = reports.Single(r => !r.Upload);
        Assert.Equal("/back.bin", fromServer.Path);
        Assert.Equal(2048, fromServer.Bytes);
        Assert.True(fromServer.Ok);
    }

    [Fact]
    public async Task A_throwing_listener_does_not_break_a_session_or_a_transfer()
    {
        await using var s = await TestServer.StartAsync();
        s.Server.SignIn += _ => throw new InvalidOperationException("boom");
        s.Server.Transfer += _ => throw new InvalidOperationException("boom");
        s.Server.Transfer += _ => throw new InvalidOperationException("boom again");

        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw)
        {
            Assert.StartsWith("230", await raw.LoginAsync());
            var up = await raw.PasvAsync();
            using (var data = new TcpClient())
            {
                await data.ConnectAsync(up);
                Assert.StartsWith("150", await raw.SendAsync("STOR still-works.bin"));
                await data.GetStream().WriteAsync(new byte[10]);
                data.Client.Shutdown(SocketShutdown.Send);
                Assert.StartsWith("226", await raw.ReadAsync());
            }
        }
        Assert.Equal(10, new FileInfo(s.Root.Combine("still-works.bin")).Length);
    }
}
