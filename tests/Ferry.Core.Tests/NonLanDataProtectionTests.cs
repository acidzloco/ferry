using System.Net.Sockets;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>Outside the local network file data travels only over TLS (PROT P), like the commands do.</summary>
public class NonLanDataProtectionTests
{
    private static async Task<RawFtp> OutsideClient(TestServer s, string? prot)
    {
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        await raw.StartTlsAsync();
        Assert.StartsWith("230", await raw.LoginAsync());
        Assert.StartsWith("200", await raw.SendAsync("PBSZ 0"));
        if (prot != null) Assert.StartsWith("200", await raw.SendAsync("PROT " + prot));
        return raw;
    }

    [Theory]
    [InlineData("C", "LIST")]
    [InlineData("C", "RETR secret.txt")]
    [InlineData("C", "STOR upload.txt")]
    [InlineData("C", "STOR secret.txt")] // refused before the existing file is emptied
    [InlineData("C", "APPE secret.txt")]
    [InlineData(null, "RETR secret.txt")] // never sent PROT: the default is clear
    [InlineData(null, "MLSD")]
    public async Task Outside_the_LAN_a_clear_data_channel_is_refused_before_any_data_moves(string? prot, string command)
    {
        await using var s = await TestServer.StartAsync(isLan: _ => false);
        File.WriteAllText(s.Root.Combine("secret.txt"), "private bytes");
        using var raw = await OutsideClient(s, prot);
        var data = await raw.PasvAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(data);
        Assert.StartsWith("521", await raw.SendAsync(command));
        tcp.ReceiveTimeout = 2000;
        var got = new byte[64];
        int n;
        try { n = await tcp.GetStream().ReadAsync(got).AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception e) when (e is IOException or TimeoutException or SocketException) { n = 0; }
        Assert.Equal(0, n);
        Assert.False(File.Exists(s.Root.Combine("upload.txt")));
        Assert.Equal("private bytes", File.ReadAllText(s.Root.Combine("secret.txt")));
        Assert.StartsWith("257", await raw.SendAsync("PWD")); // the session carries on
    }

    [Fact]
    public async Task Outside_the_LAN_PROT_P_transfers_work()
    {
        await using var s = await TestServer.StartAsync(isLan: _ => false);
        File.WriteAllText(s.Root.Combine("secret.txt"), "private bytes");
        await using var c = FtpServerTests.Client(s, tls: true);
        await c.Connect();
        Assert.Equal("private bytes", System.Text.Encoding.UTF8.GetString(await c.DownloadBytes("/secret.txt", CancellationToken.None) ?? []));
    }

    [Fact]
    public async Task On_the_LAN_a_clear_data_channel_still_works()
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("secret.txt"), "x");
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        await raw.LoginAsync();
        var data = await raw.PasvAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(data);
        Assert.StartsWith("150", await raw.SendAsync("RETR secret.txt"));
    }
}
