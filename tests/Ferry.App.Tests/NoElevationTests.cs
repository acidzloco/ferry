using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Ferry.App.Tests;

/// <summary>Ferry never asks for admin rights and never runs what it receives.</summary>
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
        // Downloaded or received files are never opened or run; no code path asks Windows for elevation.
        var root = Path.Combine(ThemeTests.RepoRoot(), "src");
        var starts = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file);
            if (rel.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")) continue;
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(new Regex(@"""runas""", RegexOptions.IgnoreCase), text);
            Assert.DoesNotContain("ShellExecuteEx", text);
            if (Regex.IsMatch(text, @"Process\.Start\(|UseShellExecute\s*=\s*true|Launcher\.Launch(File|Uri)Async")) starts.Add(rel);
        }
        Assert.Equal([Path.Combine("Ferry.App", "Services", "IAppLauncher.cs")], starts);
    }
}
