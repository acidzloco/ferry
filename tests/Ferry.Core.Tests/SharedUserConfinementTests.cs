using System.Net;
using System.Net.Sockets;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>A shared user stays inside their folder by every command, not just in listings.</summary>
public class SharedUserConfinementTests
{
    private static async Task<RawFtp> LoggedIn(TestServer s)
    {
        var (raw, _) = await RawFtp.ConnectAsync(s.Port);
        Assert.StartsWith("230", await raw.LoginAsync());
        return raw;
    }

    private static void Protect(string path) =>
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden | FileAttributes.System);

    [Theory]
    [InlineData("RETR desktop.ini")]
    [InlineData("SIZE desktop.ini")]
    [InlineData("MDTM desktop.ini")]
    [InlineData("MLST desktop.ini")]
    [InlineData("DELE desktop.ini")]
    [InlineData("RNFR desktop.ini")]
    [InlineData("STOR desktop.ini")]
    [InlineData("APPE desktop.ini")]
    [InlineData("CWD vault")]
    [InlineData("LIST vault")]
    [InlineData("MLSD vault")]
    [InlineData("RETR vault/inside.txt")]
    [InlineData("SIZE vault/inside.txt")]
    [InlineData("STOR vault/new.txt")]
    [InlineData("MKD vault/new")]
    [InlineData("RMD vault")]
    [InlineData("RNFR vault")]
    public async Task Protected_items_named_directly_are_refused_by_every_command(string command)
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("desktop.ini"), "[.ShellClassInfo]");
        Protect(s.Root.Combine("desktop.ini"));
        Directory.CreateDirectory(s.Root.Combine("vault"));
        File.WriteAllText(s.Root.Combine("vault", "inside.txt"), "x");
        Protect(s.Root.Combine("vault"));
        using var raw = await LoggedIn(s);
        await raw.SendAsync("TYPE I");
        var reply = await raw.SendAsync(command);
        Assert.True(reply.StartsWith("550") || reply.StartsWith("553") || reply.StartsWith("501"), $"{command} -> {reply}");
        Assert.Equal("[.ShellClassInfo]", File.ReadAllText(s.Root.Combine("desktop.ini")));
        Assert.True(File.Exists(s.Root.Combine("vault", "inside.txt")));
        Assert.False(File.Exists(s.Root.Combine("vault", "new.txt")));
    }

    [Fact]
    public async Task Hidden_but_not_system_files_stay_reachable()
    {
        // Only Hidden+System (what Windows protects) is off limits; a plain hidden file the owner shared is not.
        if (!OperatingSystem.IsWindows()) return;
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("notes.txt"), "mine");
        File.SetAttributes(s.Root.Combine("notes.txt"), FileAttributes.Hidden);
        using var raw = await LoggedIn(s);
        Assert.StartsWith("213", await raw.SendAsync("SIZE notes.txt"));
    }

    [Theory]
    [InlineData("RETR CON")]
    [InlineData("STOR NUL")]
    [InlineData("RETR COM1.txt")]
    [InlineData("STOR secret.")]
    [InlineData("STOR secret ")]
    [InlineData("RETR file.txt:stream")]
    [InlineData("STOR file.txt::$DATA")]
    [InlineData("RETR \\\\?\\C:\\Windows\\win.ini")]
    [InlineData("RETR //?/C:/Windows/win.ini")]
    [InlineData("RETR C:/Windows/win.ini")]
    [InlineData("CWD \\\\localhost\\c$")]
    public async Task Special_names_are_refused_through_the_server(string command)
    {
        await using var s = await TestServer.StartAsync();
        File.WriteAllText(s.Root.Combine("file.txt"), "x");
        using var raw = await LoggedIn(s);
        var reply = await raw.SendAsync(command);
        Assert.True(reply.StartsWith("550") || reply.StartsWith("553") || reply.StartsWith("501"), $"{command} -> {reply}");
        Assert.Single(Directory.GetFileSystemEntries(s.Root.Path)); // nothing created
    }

    [Fact]
    public async Task A_folder_swapped_for_a_junction_mid_session_does_not_lead_outside()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var s = await TestServer.StartAsync();
        using var outside = new TempDir();
        File.WriteAllText(Path.Combine(outside.Path, "secret.txt"), "outside");
        Directory.CreateDirectory(s.Root.Combine("sub"));
        File.WriteAllText(s.Root.Combine("sub", "secret.txt"), "inside");
        using var raw = await LoggedIn(s);
        Assert.StartsWith("250", await raw.SendAsync("CWD sub"));
        Assert.StartsWith("213", await raw.SendAsync("SIZE secret.txt"));
        // Someone on the PC swaps the folder for a link to elsewhere while the session sits in it.
        Directory.Delete(s.Root.Combine("sub"), recursive: true);
        Assert.True(TestLinks.CreateDirectoryLink(s.Root.Combine("sub"), outside.Path));
        Assert.StartsWith("550", await raw.SendAsync("SIZE secret.txt"));
        Assert.StartsWith("550", await raw.SendAsync("RETR secret.txt"));
        Assert.StartsWith("550", await raw.SendAsync("CWD ."));
    }

    [Fact]
    public async Task A_link_to_outside_reached_by_its_short_name_is_refused_by_the_server()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var s = await TestServer.StartAsync();
        using var outside = new TempDir();
        File.WriteAllText(Path.Combine(outside.Path, "secret.txt"), "outside");
        Assert.True(TestLinks.CreateDirectoryLink(s.Root.Combine("a-long-link-name"), outside.Path));
        var shortName = new DirectoryInfo(s.Root.Combine("a-long-link-name")).FullName;
        using var raw = await LoggedIn(s);
        foreach (var name in new[] { "a-long-link-name", "A-LONG~1" })
        {
            Assert.StartsWith("550", await raw.SendAsync($"SIZE {name}/secret.txt"));
            Assert.StartsWith("550", await raw.SendAsync($"CWD {name}"));
        }
    }
}
