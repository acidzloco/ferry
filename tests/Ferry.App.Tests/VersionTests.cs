using System.Xml.Linq;
using Ferry.App.ViewModels;

namespace Ferry.App.Tests;

public class VersionTests
{
    private static string ProductVersion()
    {
        var props = XDocument.Load(Path.Combine(ThemeTests.RepoRoot(), "Directory.Build.props"));
        return props.Descendants("Version").Single().Value;
    }

    [Fact]
    public void Sidebar_and_settings_show_the_product_version()
    {
        var version = ProductVersion();
        Assert.Equal("v" + version, MainViewModel.AppVersionText);
        Assert.Equal("Ferry " + version, SettingsViewModel.AppVersionText);
    }

    [Fact]
    public void Version_is_0_17_0()
    {
        Assert.Equal("0.19.1", ProductVersion());
        Assert.Equal("Ferry 0.19.1", SettingsViewModel.AppVersionText);
    }

    [Fact]
    public void Notices_ship_with_the_exe()
    {
        // Ferry.Desktop copies it to its output (and next to the exe when published); this project references it.
        var shipped = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md");
        Assert.True(File.Exists(shipped), shipped);
        var text = File.ReadAllText(shipped);
        Assert.Contains("Concentus", text);
        Assert.Contains("Redistributions in binary form must reproduce", text); // the BSD clause, in full
        Assert.Contains("NAudio", text);
        Assert.Contains("MIT, BSD-3-Clause and Apache-2.0", text);
        Assert.Contains("ModelContextProtocol.Core | 2.4.1", text); // AI helpers' SDK, pinned
        Assert.Contains("ZXing.Net | 0.16.11", text); // pairing codes
        Assert.Contains("Apache-2.0 components in an MIT app", text);
        Assert.Contains("TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION", text); // the Apache text, in full
    }

    [Fact]
    public void Only_one_place_sets_the_version() =>
        Assert.DoesNotContain("<Version>", File.ReadAllText(Path.Combine(ThemeTests.RepoRoot(), "src", "Ferry.Desktop", "Ferry.Desktop.csproj")));
}
