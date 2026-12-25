using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Ferry.App.Tests;

/// <summary>Ferry never runs what it receives, and asks for admin rights in one place only: the firewall's Allow button.</summary>
public class NoElevationTests
{
    [Fact]
    public void Ferry_runs_as_the_signed_in_user_never_as_admin()
    {
        var manifest = XDocument.Load(Path.Combine(ThemeTests.RepoRoot(), "src", "Ferry.Desktop", "app.manifest"));
        // No element means asInvoker; any element present must say so, without UI access.
        foreach (var e in manifest.Descendants().Where(e => e.Name.LocalName == "requestedExecutionLevel"))
        {
            Assert.Equal("asInvoker", (string?)e.Attribute("level"));
            Assert.Equal("false", (string?)e.Attribute("uiAccess") ?? "false");
        }
    }

    [Fact]
    public void The_only_program_Ferry_starts_is_an_installed_streaming_app_for_Play()
    {
        // Downloaded or received files are never opened or run. The one elevation starts Ferry itself with a fixed switch.
        var firewall = Path.Combine("Ferry.Desktop", "WindowsFirewall.cs");
        var tailscale = Path.Combine("Ferry.App", "Services", "TailscalePeers.cs");
        var root = Path.Combine(ThemeTests.RepoRoot(), "src");
        var support = Path.Combine("Ferry.App", "Views", "SupportButton.cs");
        var starts = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file);
            if (rel.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")) continue;
            var text = File.ReadAllText(file);
            if (rel == firewall)
            {
                Assert.Single(Regex.Matches(text, @"Process\.Start\("));
                Assert.Contains("Process.Start(new ProcessStartInfo(program, AllowSwitch) { UseShellExecute = true, Verb = \"runas\" })", text);
                continue;
            }
            if (rel == tailscale)
            {
                Assert.Single(Regex.Matches(text, @"Process\.Start\("));
                Assert.DoesNotMatch(new Regex(@"""runas""", RegexOptions.IgnoreCase), text);
                Assert.Contains("UseShellExecute = false", text);
                continue;
            }
            if (rel == support)
            {
                // The browser, for one fixed https address: never a file, never an address from outside.
                Assert.Single(Regex.Matches(text, @"new Uri\(|Uri Page = new\("));
                Assert.Contains("public static readonly Uri Page = new(\"https://buymeacoffee.com/acidz\");", text);
                Assert.Single(Regex.Matches(text, @"Launch\w*Async"));
                Assert.Contains("top.Launcher.LaunchUriAsync(Page)", text);
                Assert.DoesNotContain("Process", text);
                continue;
            }
            Assert.DoesNotMatch(new Regex(@"""runas""", RegexOptions.IgnoreCase), text);
            Assert.DoesNotContain("ShellExecuteEx", text);
            if (Regex.IsMatch(text, @"Process\.Start\(|UseShellExecute\s*=\s*true|Launcher\.Launch(File|Uri)Async")) starts.Add(rel);
        }
        Assert.Equal([Path.Combine("Ferry.App", "Services", "IAppLauncher.cs")], starts);
    }
}
