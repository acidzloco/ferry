using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>Random and hostile command lines: the session answers each with a valid reply and keeps working.</summary>
public partial class FtpParserFuzzTests
{
    // Left out: commands that wait for a data connection or change the channel (PASV/EPSV wait 30 s for a client,
    // AUTH starts TLS, QUIT ends the session) and USER/PASS (a bare USER logs out, and failed PASSes trip the brute-force
    // block by design) — they are covered by their own tests.
    private static readonly string[] Commands =
    [
        "NOOP", "SYST", "FEAT", "HELP", "OPTS", "PBSZ", "PROT", "TYPE", "MODE", "STRU", "PWD", "XPWD",
        "CWD", "XCWD", "CDUP", "PORT", "EPRT", "LIST", "NLST", "MLSD", "MLST", "SIZE", "MDTM", "REST", "RETR", "STOR",
        "APPE", "DELE", "MKD", "RMD", "RNFR", "RNTO", "ABOR", "SITE", "XYZZY", "",
    ];

    private static readonly string[] Args =
    [
        "", " ", "/", "..", "../..", "\\", "C:\\Windows", "CON", "a.", "x\0y", "\uFFFD", "*", "%s%n", "|||", ",,,,,",
        "127,0,0,1,0,21", "|1|127.0.0.2|5000|", "UTF8 ON", "-1", "99999999999999999999", "sub", "sub/../..", "é",
    ];

    [GeneratedRegex(@"^\d{3}[ -]")]
    private static partial Regex ReplyLine();

    [Fact]
    public async Task Random_command_lines_always_get_a_valid_reply_and_the_server_survives()
    {
        await using var s = await TestServer.StartAsync();
        Directory.CreateDirectory(s.Root.Combine("sub"));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        var rng = new Random(1217);
        for (var i = 0; i < 1500; i++)
        {
            var cmd = Commands[rng.Next(Commands.Length)];
            cmd = rng.Next(3) switch { 0 => cmd.ToLowerInvariant(), 1 => MixCase(cmd, rng), _ => cmd };
            var line = rng.Next(4) == 0 ? cmd : cmd + " " + Args[rng.Next(Args.Length)];
            var reply = await raw.SendAsync(line).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Matches(ReplyLine(), reply);
        }
        Assert.StartsWith("200", await raw.SendAsync("NOOP"));
    }

    [Fact]
    public async Task Raw_bytes_oversize_lines_NUL_and_invalid_utf8_are_answered()
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        var rng = new Random(4096);
        for (var i = 0; i < 300; i++)
        {
            var length = rng.Next(6) == 0 ? rng.Next(4097, 20_000) : rng.Next(0, 300);
            var bytes = new byte[length];
            rng.NextBytes(bytes);
            for (var j = 0; j < bytes.Length; j++) if (bytes[j] is (byte)'\n' or (byte)'\r') bytes[j] = 0xFF; // one line each
            var reply = await raw.SendBytesAsync(bytes).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Matches(ReplyLine(), reply);
        }
        Assert.StartsWith("200", await raw.SendAsync("NOOP"));
        Assert.StartsWith("257", await raw.SendAsync("PWD"));
    }

    [Fact]
    public async Task An_endless_line_without_newline_does_not_grow_memory_or_block_others()
    {
        await using var s = await TestServer.StartAsync();
        var (flood, _) = await RawFtp.ConnectAsync(s.Port);
        using var _f = flood;
        var junk = new byte[64 * 1024];
        Array.Fill(junk, (byte)'A');
        for (var i = 0; i < 64; i++) await flood.WriteRawAsync(junk); // 4 MB, no newline
        var (other, _) = await RawFtp.ConnectAsync(s.Port);
        using var _o = other;
        Assert.StartsWith("230", await other.LoginAsync());
        Assert.StartsWith("500", await flood.SendBytesAsync([]).WaitAsync(TimeSpan.FromSeconds(10))); // the newline ends it
        Assert.StartsWith("530", await flood.SendAsync("PWD")); // and the session still works (not logged in)
    }

    [Theory]
    [InlineData("MKD a|b")]
    [InlineData("DELE a<b")]
    [InlineData("RMD what?")]
    [InlineData("SIZE *.txt")]
    public async Task Names_Windows_cannot_store_get_550_and_the_session_goes_on(string line)
    {
        await using var s = await TestServer.StartAsync();
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        Assert.StartsWith("550", await raw.SendAsync(line));
        Assert.StartsWith("257", await raw.SendAsync("PWD"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("\\")]
    [InlineData(".")]
    [InlineData("sub/..")]
    public async Task The_root_itself_cannot_be_renamed(string root)
    {
        await using var s = await TestServer.StartAsync();
        Directory.CreateDirectory(s.Root.Combine("sub"));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        Assert.StartsWith("550", await raw.SendAsync("RNFR " + root));
        Assert.True(Directory.Exists(s.Root.Path));
    }

    [Fact]
    public async Task Moving_a_folder_into_itself_is_refused_and_the_session_goes_on()
    {
        await using var s = await TestServer.StartAsync();
        Directory.CreateDirectory(s.Root.Combine("a"));
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        Assert.StartsWith("350", await raw.SendAsync("RNFR a"));
        Assert.StartsWith("550", await raw.SendAsync("RNTO a/b"));
        Assert.StartsWith("257", await raw.SendAsync("PWD"));
        Assert.True(Directory.Exists(s.Root.Combine("a")));
    }

    [Fact]
    public async Task Deleting_a_file_another_program_has_open_gets_550_and_the_session_goes_on()
    {
        await using var s = await TestServer.StartAsync();
        var path = s.Root.Combine("busy.txt");
        File.WriteAllText(path, "in use");
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        using var _r = raw;
        Assert.StartsWith("230", await raw.LoginAsync());
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.StartsWith("550", await raw.SendAsync("DELE busy.txt"));
            Assert.StartsWith("550", await raw.SendAsync("RNFR busy.txt") is var r && r.StartsWith("350") ? await raw.SendAsync("RNTO moved.txt") : r);
        }
        Assert.StartsWith("257", await raw.SendAsync("PWD"));
        Assert.True(File.Exists(path));
    }

    private static string MixCase(string s, Random rng) =>
        string.Concat(s.Select(c => rng.Next(2) == 0 ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));
}
