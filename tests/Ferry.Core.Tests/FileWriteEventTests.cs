using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

public class FileWriteEventTests
{
    private static async Task<(TestServer Server, RawFtp Raw, ConcurrentQueue<FileWriteEvent> Events)> StartAsync()
    {
        var s = await TestServer.StartAsync();
        var events = new ConcurrentQueue<FileWriteEvent>();
        s.Server.FileWrite += events.Enqueue;
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        await raw.LoginAsync();
        Assert.StartsWith("200", await raw.SendAsync("TYPE I"));
        return (s, raw, events);
    }

    private static async Task UploadAsync(RawFtp raw, string verb, string name, byte[] bytes)
    {
        var data = await raw.PasvAsync();
        using (var tcp = new TcpClient())
        {
            await tcp.ConnectAsync(data);
            Assert.StartsWith("150", await raw.SendAsync($"{verb} {name}"));
            await tcp.GetStream().WriteAsync(bytes);
        }
        Assert.StartsWith("226", await raw.ReadAsync());
    }

    private static async Task<FileWriteEvent[]> SettleAsync(ConcurrentQueue<FileWriteEvent> events, int count)
    {
        for (var i = 0; i < 200 && events.Count < count; i++) await Task.Delay(10);
        await Task.Delay(50);
        return events.ToArray();
    }

    [Fact]
    public async Task Stor_raises_started_then_completed()
    {
        var (s, raw, events) = await StartAsync();
        await using var _ = s; using var __ = raw;
        await UploadAsync(raw, "STOR", "a.bin", new byte[5000]);
        var path = Path.GetFullPath(s.Root.Combine("a.bin"));
        Assert.Equal(
            [new FileWriteEvent(path, FileWriteStage.Started), new FileWriteEvent(path, FileWriteStage.Completed)],
            await SettleAsync(events, 2));
    }

    [Fact]
    public async Task Dropped_upload_raises_incomplete()
    {
        // Plain FTP can't tell a dropped data connection from a clean end of file, so "incomplete" is the transfer
        // being cut off on the server side: here Ferry shuts its server down in the middle of a phone's upload.
        var (s, raw, events) = await StartAsync();
        using var __ = raw;
        var data = await raw.PasvAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(data);
        Assert.StartsWith("150", await raw.SendAsync("STOR big.bin"));
        await tcp.GetStream().WriteAsync(new byte[100_000]);
        for (var i = 0; i < 200 && events.IsEmpty; i++) await Task.Delay(10);
        await s.DisposeAsync();
        var path = Path.GetFullPath(s.Root.Combine("big.bin"));
        Assert.Equal(
            [new FileWriteEvent(path, FileWriteStage.Started), new FileWriteEvent(path, FileWriteStage.Incomplete)],
            await SettleAsync(events, 2));
    }

    [Fact]
    public async Task Appe_and_rnto_raise_completed()
    {
        var (s, raw, events) = await StartAsync();
        await using var _ = s; using var __ = raw;
        File.WriteAllBytes(s.Root.Combine("x.bin"), new byte[10]);
        await UploadAsync(raw, "APPE", "x.bin", Encoding.ASCII.GetBytes("more"));
        Assert.StartsWith("350", await raw.SendAsync("RNFR x.bin"));
        Assert.StartsWith("250", await raw.SendAsync("RNTO y.bin"));
        var x = Path.GetFullPath(s.Root.Combine("x.bin"));
        var y = Path.GetFullPath(s.Root.Combine("y.bin"));
        Assert.Equal(
            [new FileWriteEvent(x, FileWriteStage.Started), new FileWriteEvent(x, FileWriteStage.Completed), new FileWriteEvent(y, FileWriteStage.Completed)],
            await SettleAsync(events, 3));
    }

    [Fact]
    public async Task Refused_stor_raises_nothing()
    {
        var (s, raw, events) = await StartAsync();
        await using var _ = s; using var __ = raw;
        Assert.StartsWith("553", await raw.SendAsync("STOR nofolder/a.bin")); // parent missing
        Assert.Empty(await SettleAsync(events, 1));
    }
}
