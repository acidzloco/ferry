using System.Net;
using System.Text.Json;
using Ferry.Core.Server;
using Ferry.Core.Tests.TestUtil;

namespace Ferry.Core.Tests;

/// <summary>A user's shared folder can't expose the whole PC or a place Windows runs things from.</summary>
public class ShareRootTests
{
    private static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public static TheoryData<string> Refused()
    {
        var d = new TheoryData<string>();
        if (!OperatingSystem.IsWindows()) return d;
        var profile = Folder(Environment.SpecialFolder.UserProfile);
        foreach (var p in new[]
        {
            Path.GetPathRoot(Environment.SystemDirectory)!,                    // C:\
            Folder(Environment.SpecialFolder.Windows),
            Environment.SystemDirectory,                                       // inside Windows
            Folder(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "Common Files"),
            Folder(Environment.SpecialFolder.ProgramFilesX86),
            Folder(Environment.SpecialFolder.CommonApplicationData),           // ProgramData (holds the all-users Startup)
            Path.Combine(Folder(Environment.SpecialFolder.CommonApplicationData), "Microsoft"),
            Path.GetDirectoryName(profile)!,                                   // C:\Users
            profile,
            Path.Combine(profile, "AppData"),
            Folder(Environment.SpecialFolder.ApplicationData),                 // %APPDATA%
            Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), "Ferry"),
            Folder(Environment.SpecialFolder.Startup),
            Folder(Environment.SpecialFolder.CommonStartup),
            Folder(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"), // on PATH
            Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Folder(Environment.SpecialFolder.DesktopDirectory),
            Folder(Environment.SpecialFolder.MyDocuments),                     // holds the PowerShell profiles
            Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "PowerShell"),
            Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell"),
            Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "PowerShell", "Modules"),
            Path.Combine(profile, ".ssh"),                                     // ssh config can run commands
            AppContext.BaseDirectory,                                          // Ferry's own folder
            Path.Combine(AppContext.BaseDirectory, "share"),
        })
            d.Add(p);
        return d;
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Places_that_expose_the_PC_or_run_things_are_refused(string root) =>
        Assert.NotNull(ShareRoot.Problem(root));

    public static TheoryData<string> Allowed()
    {
        var d = new TheoryData<string> { Path.GetTempPath() + "ferry-share", @"M:\share" };
        if (!OperatingSystem.IsWindows()) return d;
        d.Add(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "FerryShare"));
        d.Add(Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "Ferry share"));
        d.Add(Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "to send"));
        return d;
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    public void A_folder_made_for_sharing_is_allowed(string root) => Assert.Null(ShareRoot.Problem(root));

    [Fact]
    public void A_link_to_a_refused_folder_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var link = dir.Combine("innocent");
        Assert.True(TestLinks.CreateDirectoryLink(link, Folder(Environment.SpecialFolder.Windows)));
        Assert.NotNull(ShareRoot.Problem(link));
        Assert.NotNull(ShareRoot.Problem(Path.Combine(link, "System32")));
        Assert.NotNull(ShareRoot.Problem(Path.Combine(link, "not-there-yet")));
    }

    [Fact]
    public void A_short_name_of_a_refused_folder_is_refused()
    {
        var shortName = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "", "PROGRA~1");
        if (!OperatingSystem.IsWindows() || !Directory.Exists(shortName)) return; // 8.3 names off on this drive
        Assert.NotNull(ShareRoot.Problem(shortName));
        Assert.NotNull(ShareRoot.Problem(shortName.ToLowerInvariant() + @"\"));
    }

    [Fact]
    public void A_folder_on_PATH_is_refused_and_so_is_anything_holding_it()
    {
        using var dir = new TempDir();
        var onPath = dir.Combine("bin");
        Directory.CreateDirectory(onPath);
        var share = dir.Combine("share");
        Directory.CreateDirectory(share);

        Assert.NotNull(ShareRoot.Problem(onPath, [onPath]));
        Assert.NotNull(ShareRoot.Problem(dir.Path, [onPath]));     // holds a PATH folder: the writer can plant a command there
        Assert.Null(ShareRoot.Problem(share, [onPath]));           // a sibling is fine
        Assert.Null(ShareRoot.Problem(onPath, []));                // not on PATH, no rule
        if (OperatingSystem.IsWindows()) Assert.NotNull(ShareRoot.Problem(onPath.ToLowerInvariant() + @"\", [onPath]));
        Assert.Contains("PATH", ShareRoot.Problem(onPath, [onPath]));
    }

    [Fact]
    public void The_user_store_refuses_an_unsafe_folder_and_says_why()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var store = new UserStore(dir.Combine("users.json"));
        var e = Assert.Throws<ArgumentException>(() => store.AddOrUpdate("ali", "rahsia123", @"C:\", false));
        Assert.Contains("whole drive", e.Message);
        store.AddOrUpdate("ali", "rahsia123", dir.Path, false);
        Assert.Throws<ArgumentException>(() => store.Rename("ali", "ali", "rahsia123", Folder(Environment.SpecialFolder.Startup), false));
        Assert.Equal(dir.Path, store.Users.Single().RootPath);
    }

    [Fact]
    public async Task An_unsafe_folder_written_into_the_json_by_hand_cannot_log_in()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var data = new TempDir();
        var json = data.Combine("users.json");
        File.WriteAllText(json, JsonSerializer.Serialize(new[]
        {
            new FtpUser("ali", PasswordHasher.Hash("rahsia123"), Folder(Environment.SpecialFolder.Windows), true),
        }));
        var log = new List<string>();
        var options = new FtpServerOptions { Port = 0, BindAddress = IPAddress.Loopback };
        await using var server = new FtpServer(options, new UserStore(json),
            CertificateProvider.LoadOrCreate(Path.Combine(Path.GetTempPath(), "ferry-test-cert.pfx")));
        server.Activity += m => { lock (log) log.Add(m); };
        await server.StartAsync(CancellationToken.None);
        var (raw, _) = await RawFtp.ConnectAsync(server.Port);
        using (raw)
        {
            await raw.SendAsync("USER ali");
            Assert.StartsWith("530", await raw.SendAsync("PASS rahsia123"));
            Assert.StartsWith("530", await raw.SendAsync("PWD"));
        }
        lock (log) Assert.Contains(log, m => m.Contains("ali") && m.Contains("not allowed"));
    }
}

/// <summary>Tests that change something the whole test process sees: they run alone.</summary>
[CollectionDefinition(nameof(ProcessWide), DisableParallelization = true)]
public sealed class ProcessWide;

[Collection(nameof(ProcessWide))] // changes PATH, and every user store checks it
public class ShareRootPathTests
{
    [Fact]
    public void The_process_PATH_directories_are_read_without_quotes_or_relative_entries()
    {
        var real = ShareRoot.PathDirs();
        Assert.All(real, d => Assert.True(Path.IsPathFullyQualified(d) && !d.Contains('"')));
        Assert.All(real, d => Assert.False(d.EndsWith('\\') || d.EndsWith('/'), "no trailing separator kept: " + d));

        using var dir = new TempDir();
        if (OperatingSystem.IsWindows())
        {
            var old = Environment.GetEnvironmentVariable("PATH");
            try
            {
                Environment.SetEnvironmentVariable("PATH", $"\"{dir.Path}\";relative\\dir;;{Path.GetTempPath()}");
                var dirs = ShareRoot.PathDirs();
                Assert.Contains(dir.Path, dirs);
                Assert.DoesNotContain("relative\\dir", dirs);
                Assert.NotNull(ShareRoot.Problem(dir.Path)); // now on the real PATH: refused
            }
            finally { Environment.SetEnvironmentVariable("PATH", old); }
        }
    }
}
