using System.Net.Sockets;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>A read-only user changes nothing by any command; no user can make the server run anything.</summary>
public class ReadOnlyMatrixTests
{
    private static string Snapshot(string root) => string.Join("\n",
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order()
            .Select(p => File.Exists(p) ? $"{p}={File.ReadAllText(p)}|{File.GetLastWriteTimeUtc(p).Ticks}" : p + "/"));

    [Theory]
    [InlineData("STOR new.txt")]
    [InlineData("STOR keep.txt")]
    [InlineData("APPE keep.txt")]
    [InlineData("STOU")]
    [InlineData("STOU new.txt")]
    [InlineData("DELE keep.txt")]
    [InlineData("RNFR keep.txt", "RNTO moved.txt")]
    [InlineData("RNTO moved.txt")]
    [InlineData("MKD newdir")]
    [InlineData("XMKD newdir")]
    [InlineData("MKD sub/newdir")]
    [InlineData("RMD sub")]
    [InlineData("XRMD sub")]
    [InlineData("SITE CHMOD 777 keep.txt")]
    [InlineData("SITE MKDIR newdir")]
    [InlineData("SITE EXEC cmd.exe /c echo x > pwned.txt")]
    [InlineData("MFMT 20000101000000 keep.txt")]
    [InlineData("MFCT 20000101000000 keep.txt")]
    [InlineData("SITE UTIME 20000101000000 keep.txt")]
    [InlineData("ALLO 1000", "STOR new.txt")]
    [InlineData("REST 3", "STOR keep.txt")]
    public async Task A_read_only_user_changes_nothing(params string[] commands)
    {
        await using var s = await TestServer.StartAsync(readOnly: true);
        File.WriteAllText(s.Root.Combine("keep.txt"), "original");
        Directory.CreateDirectory(s.Root.Combine("sub"));
        var before = Snapshot(s.Root.Path);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        var data = await raw.PasvAsync();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(data);
        string reply = "";
        foreach (var c in commands) reply = await raw.SendAsync(c);
        Assert.Matches("^(5\\d\\d|350|200)", reply);
        Assert.DoesNotMatch("^(1|2[25])", reply); // nothing opened or completed
        await tcp.GetStream().WriteAsync("upload bytes"u8.ToArray()); // a STOR that slipped through would take these
        await Task.Delay(100);
        Assert.StartsWith("257", await raw.SendAsync("PWD"));
        Assert.Equal(before, Snapshot(s.Root.Path));
    }

    [Theory]
    [InlineData("SITE EXEC cmd.exe /c echo x > pwned.txt")]
    [InlineData("SITE CHMOD 777 keep.txt")]
    [InlineData("SITE")]
    [InlineData("EXEC cmd.exe")]
    [InlineData("SITE HELP")]
    public async Task No_command_makes_the_server_run_anything(string command)
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("keep.txt"), "original");
        var before = Snapshot(s.Root.Path);
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        Assert.Matches("^50[0-4]", await raw.SendAsync(command));
        Assert.Equal(before, Snapshot(s.Root.Path));
        Assert.False(File.Exists(Path.Combine(Environment.CurrentDirectory, "pwned.txt")));
    }
}
