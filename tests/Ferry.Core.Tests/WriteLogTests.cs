using System.Net;
using System.Net.Sockets;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

/// <summary>Who changed what in the shared folders, and when — never file contents.</summary>
public class WriteLogTests
{
    [Fact]
    public void A_line_has_time_user_address_verb_and_path()
    {
        using var dir = new TempDir();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 30, 0, TimeSpan.Zero));
        var log = new WriteLog(dir.Combine("w.log"), time: time);
        log.Record("ali", IPAddress.Parse("192.168.1.20"), "RNTO", "/games/a.pkg", "/games/b.pkg");
        Assert.Equal("2026-12-17T10:30:00Z\tali\t192.168.1.20\tRNTO\t/games/a.pkg\t/games/b.pkg" + Environment.NewLine,
            File.ReadAllText(dir.Combine("w.log")));
    }

    [Fact]
    public void A_file_name_cannot_forge_extra_lines()
    {
        using var dir = new TempDir();
        var log = new WriteLog(dir.Combine("w.log"));
        log.Record("ali", IPAddress.Loopback, "STOR", "/x\tfake\r\n2026-01-01T00:00:00Z\tadmin\t1.2.3.4\tDELE\t/all");
        var lines = File.ReadAllLines(dir.Combine("w.log"));
        Assert.Single(lines);
        Assert.Equal(5, lines[0].Split('\t').Length);
    }

    [Fact]
    public void The_log_rotates_instead_of_growing_forever()
    {
        using var dir = new TempDir();
        var log = new WriteLog(dir.Combine("w.log"), maxBytes: 10_000);
        for (var i = 0; i < 2_000; i++) log.Record("ali", IPAddress.Loopback, "STOR", $"/file{i}.bin");
        Assert.True(new FileInfo(dir.Combine("w.log")).Length <= 10_000 + 200);
        Assert.True(File.Exists(dir.Combine("w.log.1")));
        Assert.Contains("/file1999.bin", File.ReadAllText(dir.Combine("w.log")));
        Assert.Equal(2, Directory.GetFiles(dir.Path).Length);
    }

    [Fact]
    public async Task The_server_records_every_completed_write_with_the_users_path_only()
    {
        using var logDir = new TempDir();
        var path = Path.Combine(logDir.Path, "writes.log");
        await using var s = await TestServer.StartAsync(o => o.WriteLog = new WriteLog(path));
        File.WriteAllText(s.Root.Combine("old.txt"), "secret contents");
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using (raw)
        {
            await raw.LoginAsync();
            Assert.StartsWith("257", await raw.SendAsync("MKD games"));
            Assert.StartsWith("350", await raw.SendAsync("RNFR old.txt"));
            Assert.StartsWith("250", await raw.SendAsync("RNTO games/new.txt"));
            var data = await raw.PasvAsync();
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync(data);
                Assert.StartsWith("150", await raw.SendAsync("STOR games/up.bin"));
                await tcp.GetStream().WriteAsync("uploaded contents"u8.ToArray());
            }
            Assert.StartsWith("226", await raw.ReadAsync());
            Assert.StartsWith("250", await raw.SendAsync("DELE games/new.txt"));
            Assert.StartsWith("250", await raw.SendAsync("CWD games"));
            Assert.StartsWith("250", await raw.SendAsync("DELE up.bin"));
            Assert.StartsWith("250", await raw.SendAsync("CWD /"));
            Assert.StartsWith("250", await raw.SendAsync("RMD games"));
            Assert.StartsWith("550", await raw.SendAsync("DELE missing.txt")); // refused: not a write
        }
        var lines = File.ReadAllLines(path).Select(l => string.Join(' ', l.Split('\t').Skip(1))).ToList();
        Assert.Equal(new[]
        {
            "ali 127.0.0.1 MKD /games",
            "ali 127.0.0.1 RNTO /old.txt /games/new.txt",
            "ali 127.0.0.1 STOR /games/up.bin",
            "ali 127.0.0.1 DELE /games/new.txt",
            "ali 127.0.0.1 DELE /games/up.bin",
            "ali 127.0.0.1 RMD /games",
        }, lines);
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("contents", text);
        Assert.DoesNotContain(s.Root.Path, text);
        Assert.DoesNotContain(TestServer.Pass, text);
    }

    [Fact]
    public async Task One_account_cannot_be_used_from_many_places_at_once()
    {
        await using var s = await TestServer.StartAsync(o => { o.MaxAddressesPerUser = 1; o.MaxSessionsPerUser = 2; });
        var (a1, _) = await RawFtp.ConnectAsync(s.Port);
        var (a2, _) = await RawFtp.ConnectAsync(s.Port);
        var (a3, _) = await RawFtp.ConnectAsync(s.Port);
        using (a1) using (a2) using (a3)
        {
            Assert.StartsWith("230", await a1.LoginAsync());
            Assert.StartsWith("230", await a2.LoginAsync()); // a client's second connection
            Assert.StartsWith("530", await a3.LoginAsync()); // over the per-account cap
            Assert.StartsWith("221", await a1.SendAsync("QUIT"));
            await Task.Delay(200);
            var (a4, _) = await RawFtp.ConnectAsync(s.Port);
            using (a4) Assert.StartsWith("230", await a4.LoginAsync()); // room again
        }
        Assert.Contains(s.Activity, m => m.Contains("ali") && m.Contains("sessions"));
    }

    [Fact]
    public async Task Another_address_on_the_same_account_is_refused_while_the_first_is_on()
    {
        await using var s = await TestServer.StartAsync(o => o.MaxAddressesPerUser = 1);
        var (home, _) = await RawFtp.ConnectAsync(s.Port);                      // from 127.0.0.1
        using var other = await RawFtp.ConnectFromAsync(IPAddress.Parse("127.0.0.2"), s.Port);
        using (home)
        {
            Assert.StartsWith("230", await home.LoginAsync());
            Assert.StartsWith("530", await other.LoginAsync());
        }
        Assert.Contains(s.Activity, m => m.Contains("ali") && m.Contains("another address"));
    }
}
