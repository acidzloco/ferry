namespace Ferry.App.Tests;

public class AppIconTests
{
    [Fact]
    public void The_app_icon_has_every_size_Windows_asks_for()
    {
        // One ferry.ico drives the exe, taskbar, window and tray icons: Windows picks 16 (tray), 24/32/48 (taskbar and
        // Explorer at 100-200 %) and 256 (large icons). Missing sizes get scaled and look blurry.
        using var s = File.OpenRead(Path.Combine(ThemeTests.RepoRoot(), "src", "Ferry.App", "Assets", "ferry.ico"));
        using var r = new BinaryReader(s);
        Assert.Equal(0, r.ReadUInt16());
        Assert.Equal(1, r.ReadUInt16()); // icon
        var count = r.ReadUInt16();
        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var w = r.ReadByte();
            r.ReadBytes(15);
            sizes.Add(w == 0 ? 256 : w);
        }
        Assert.Superset(new HashSet<int> { 16, 24, 32, 48, 64, 256 }, sizes.ToHashSet());
    }

    [Fact]
    public void The_logo_files_ship_with_the_app_and_the_README_shows_the_logo()
    {
        var root = ThemeTests.RepoRoot();
        var assets = Path.Combine(root, "src", "Ferry.App", "Assets");
        foreach (var f in new[] { "ferry.ico", "ferry.png", "ferry-logo.svg", "ferry-logo-mono-white.svg", "ferry-tray16.svg",
                     "ferry-tray-16.png", "ferry-mono-white-256.png" })
            Assert.True(File.Exists(Path.Combine(assets, f)), f);
        // The sidebar mark: a 256 px PNG (the logo tile, not the old 23,908-byte icon's art).
        var png = File.ReadAllBytes(Path.Combine(assets, "ferry.png"));
        Assert.Equal(256, (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19]); // IHDR width
        Assert.Equal(16_849, new FileInfo(Path.Combine(assets, "ferry.ico")).Length); // Sample E's icon
        Assert.True(File.Exists(Path.Combine(root, "docs", "ferry-logo.svg")));
        Assert.True(File.Exists(Path.Combine(root, "docs", "ferry-512.png")));
        Assert.Contains("docs/ferry-logo.svg", File.ReadAllText(Path.Combine(root, "README.md")));
    }
}
