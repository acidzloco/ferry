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
    public void Only_one_place_sets_the_version() =>
        Assert.DoesNotContain("<Version>", File.ReadAllText(Path.Combine(ThemeTests.RepoRoot(), "src", "Ferry.Desktop", "Ferry.Desktop.csproj")));
}
