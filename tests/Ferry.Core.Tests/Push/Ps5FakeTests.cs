using System.Net;
using System.Net.Sockets;
using Ferry.Core.Remote;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests.Push;

public class Ps5FakeTests
{
    [Fact]
    public async Task Counts_concurrent_connections()
    {
        await using var fake = await Ps5Fake.StartAsync();
        using var a = new TcpClient();
        using var b = new TcpClient();
        await a.ConnectAsync(IPAddress.Loopback, fake.Port);
        await b.ConnectAsync(IPAddress.Loopback, fake.Port);
        await WaitUntil(() => fake.MaxConcurrent == 2);
        Assert.Equal(2, fake.Accepted);
    }

    [Fact]
    public async Task Offline_refuses_connects()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.Offline = true;
        using var c = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => c.ConnectAsync(IPAddress.Loopback, fake.Port));
        fake.Offline = false;
        using var d = new TcpClient();
        await d.ConnectAsync(IPAddress.Loopback, fake.Port);
        Assert.StartsWith("220", await ReadLineAsync(d));
    }

    [Fact]
    public async Task Silent_accepts_without_greeting()
    {
        await using var fake = await Ps5Fake.StartAsync();
        fake.Silent = true;
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, fake.Port);
        var read = ReadLineAsync(c);
        await Task.Delay(300);
        Assert.False(read.IsCompleted);
    }

    [Fact]
    public async Task Serves_a_real_ftp_login_through_the_proxy()
    {
        await using var fake = await Ps5Fake.StartAsync();
        File.WriteAllText(Path.Combine(fake.Root, "hello.txt"), "hi");
        await using var remote = RemoteFactory.Create(fake.Profile, Ps5Fake.NoTrust);
        await remote.ConnectAsync(CancellationToken.None);
        var list = await remote.ListAsync("/", CancellationToken.None);
        Assert.Contains(list, e => e.Name == "hello.txt");
        await using (var s = await remote.OpenWriteAsync("/up.bin", 0, CancellationToken.None))
            await s.WriteAsync(new byte[100_000]);
        Assert.Equal(100_000, new FileInfo(Path.Combine(fake.Root, "up.bin")).Length);
        Assert.Equal(1, fake.MaxConcurrent); // one session (its data connection is counted apart)
        Assert.Equal(1, fake.MaxConcurrentData);
    }

    [Fact]
    public async Task Size_and_appe_can_be_switched_off()
    {
        await using var fake = await Ps5Fake.StartAsync(appe: false, size: false);
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, fake.Port);
        Assert.StartsWith("220", await ReadLineAsync(c));
        var w = new StreamWriter(c.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
        await w.WriteLineAsync("SIZE x");
        Assert.StartsWith("502", await ReadLineAsync(c));
    }

    private static async Task<string> ReadLineAsync(TcpClient c)
    {
        var buf = new List<byte>();
        var one = new byte[1];
        while (await c.GetStream().ReadAsync(one) == 1)
        {
            if (one[0] == '\n') break;
            buf.Add(one[0]);
        }
        return System.Text.Encoding.ASCII.GetString(buf.ToArray()).TrimEnd('\r');
    }

    private static async Task WaitUntil(Func<bool> cond)
    {
        for (var i = 0; i < 200 && !cond(); i++) await Task.Delay(25);
        Assert.True(cond());
    }
}
