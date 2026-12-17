using System.Net;
using System.Net.Sockets;
using System.Text;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>
/// Rule 4 (FTP bounce): data connections only to or from the client's own address, never to a privileged port.
/// The control connection comes from 127.0.0.1; Windows treats all of 127/8 as local, so 127.0.0.2 plays "another
/// machine" without leaving loopback.
/// </summary>
public class FtpBounceTests
{
    private static async Task<RawFtp> LoggedIn(TestServer s)
    {
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        Assert.StartsWith("230", await raw.LoginAsync());
        return raw;
    }

    [Theory]
    [InlineData("PORT 127,0,0,2,19,136")]          // another address, port 5000
    [InlineData("PORT 10,0,0,5,19,136")]           // somewhere on the LAN
    [InlineData("EPRT |1|127.0.0.2|5000|")]
    [InlineData("EPRT |2|::1|5000|")]              // IPv6 loopback is not the client's IPv4 address
    public async Task Active_mode_to_another_address_is_refused(string command)
    {
        await using var s = await TestServer.StartAsync();
        using var raw = await LoggedIn(s);
        Assert.StartsWith("504", await raw.SendAsync(command));
        Assert.StartsWith("425", await raw.SendAsync("LIST")); // nothing was set up
    }

    [Theory]
    [InlineData("PORT 127,0,0,1,0,21")]            // port 21
    [InlineData("PORT 127,0,0,1,3,255")]           // port 1023
    [InlineData("EPRT |1|127.0.0.1|25|")]
    public async Task Active_mode_to_a_privileged_port_is_refused(string command)
    {
        await using var s = await TestServer.StartAsync();
        using var raw = await LoggedIn(s);
        Assert.StartsWith("504", await raw.SendAsync(command));
    }

    [Theory]
    [InlineData("PORT")]
    [InlineData("PORT 127,0,0,1,19")]
    [InlineData("PORT 127,0,0,1,19,300")]
    [InlineData("PORT a,b,c,d,e,f")]
    [InlineData("EPRT")]
    [InlineData("EPRT |1|127.0.0.1|0|")]
    [InlineData("EPRT |1|127.0.0.1|70000|")]
    [InlineData("EPRT |1|not-an-ip|5000|")]
    [InlineData("EPRT ||||")]
    public async Task Malformed_active_mode_is_a_syntax_error(string command)
    {
        await using var s = await TestServer.StartAsync();
        using var raw = await LoggedIn(s);
        Assert.StartsWith("501", await raw.SendAsync(command));
    }

    [Fact]
    public async Task Active_mode_back_to_the_client_itself_works()
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("hello.txt"), "hi");
        using var raw = await LoggedIn(s);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.StartsWith("200", await raw.SendAsync($"PORT 127,0,0,1,{port >> 8},{port & 0xFF}"));
            Assert.StartsWith("150", await raw.SendAsync("NLST"));
            using var data = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(data.GetStream(), Encoding.UTF8);
            Assert.Contains("hello.txt", await reader.ReadToEndAsync());
            Assert.StartsWith("226", await raw.ReadAsync());
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task Passive_data_connection_from_another_address_is_refused()
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("secret.txt"), "not for you");
        using var raw = await LoggedIn(s);
        var port = PasvPort(await raw.SendAsync("PASV"));
        Assert.StartsWith("150", await raw.SendAsync("RETR secret.txt"));
        using var intruder = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        await intruder.ConnectAsync(IPAddress.Loopback, port);
        Assert.StartsWith("425", await raw.ReadAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        // The intruder got nothing: the server dropped the connection without sending the file.
        var buffer = new byte[64];
        var read = 0;
        try { read = await intruder.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (IOException) { /* reset: also nothing */ }
        Assert.Equal(0, read);
    }

    [Theory]
    [InlineData("STOR", "keep.txt")]
    [InlineData("APPE", "keep.txt")]
    [InlineData("STOR", "fresh.txt")]
    [InlineData("APPE", "fresh.txt")]
    public async Task An_upload_whose_data_connection_is_stolen_leaves_the_folder_as_it_was(string verb, string target)
    {
        using var logDir = new TempDir();
        var log = Path.Combine(logDir.Path, "writes.log");
        await using var s = await TestServer.StartAsync(o => o.WriteLog = new Ferry.Core.Server.WriteLog(log));
        File.WriteAllText(s.Root.Combine("keep.txt"), new string('k', 1024));
        using var raw = await LoggedIn(s);
        var port = PasvPort(await raw.SendAsync("PASV"));
        Assert.StartsWith("150", await raw.SendAsync($"{verb} {target}"));
        using var intruder = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        await intruder.ConnectAsync(IPAddress.Loopback, port);
        Assert.StartsWith("425", await raw.ReadAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1024, new FileInfo(s.Root.Combine("keep.txt")).Length);
        Assert.False(File.Exists(s.Root.Combine("fresh.txt")), "a failed upload creates no file");
        Assert.False(File.Exists(log) && File.ReadAllText(log).Contains(target), "nothing changed, nothing logged");
    }

    [Fact]
    public async Task Passive_data_connection_from_the_client_address_is_accepted()
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("mine.txt"), "yours");
        using var raw = await LoggedIn(s);
        await raw.SendAsync("TYPE I");
        var port = PasvPort(await raw.SendAsync("PASV"));
        Assert.StartsWith("150", await raw.SendAsync("RETR mine.txt"));
        using var data = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await data.ConnectAsync(IPAddress.Loopback, port);
        using var reader = new StreamReader(data.GetStream(), Encoding.UTF8);
        Assert.Equal("yours", await reader.ReadToEndAsync());
        Assert.StartsWith("226", await raw.ReadAsync().WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static int PasvPort(string reply)
    {
        Assert.StartsWith("227", reply);
        var n = reply[(reply.IndexOf('(') + 1)..reply.IndexOf(')')].Split(',').Select(int.Parse).ToArray();
        return (n[4] << 8) | n[5];
    }
}
